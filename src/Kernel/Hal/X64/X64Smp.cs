using System.Runtime.InteropServices;
using System.Threading;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;

namespace DotKernel.Hal.X64
{
    // The CPUs Limine reports (#24). Its MP response and info blocks are in bootloader-reclaimable memory:
    // the hardware IDs are copied here, and the info blocks are only written (to start a CPU) before the
    // kernel reclaims that memory.
    internal sealed unsafe class X64Smp : IHalSmp
    {
        // limine_mp_response (x86-64: revision, u32 flags, u32 bsp_lapic_id, cpu_count, cpus)
        private const int ResponseCount = 16;
        private const int ResponseCpus = 24;

        // limine_mp_info (x86-64: u32 processor_id, u32 lapic_id, reserved, goto_address, extra_argument)
        private const int InfoHardwareId = 4;
        private const int InfoGotoAddress = 16;
        private const int InfoExtraArgument = 24;

        private static CpuTable s_cpus;
        private static int s_count = 1;
        private static int s_reported = 1;
        private static int s_boot;

        private const int PageBytes = 4096;
        private const int RestartDataOffset = 0x800;        // Restart.S
        private const ulong KernelCode = 0x00AF_9B00_0000_FFFF;
        private const ulong KernelData = 0x00CF_9300_0000_FFFF;
        private const uint MsrEfer = 0xC000_0080;
        private const ulong EferLongModeActive = 1UL << 10;
        private const uint Cr4PhysicalAddressExtension = 1u << 5;
        private const uint Cr4GlobalPages = 1u << 7;
        private const uint Cr4Sse = 1u << 9;
        private const uint Cr4SseExceptions = 1u << 10;
        private const ulong InitMicroseconds = 10_000;
        private const ulong StartMicroseconds = 200;

        private static ulong s_restartPage;
        private static byte* s_restartCode;

        private X64Smp()
        {
        }

        public static int CpuCount => s_count;

        public static int ReportedCount => s_reported;

        public static int BootCpuIndex => s_boot;

        public static ulong LowFrames => 2;

        public static string IpiName => X64Irq.IpiName;

        public static void Initialise(Requests* requests)
        {
            var response = requests->Mp.Response;
            if (response == null)
            {
                s_cpus.HardwareId[0] = 0;   // one CPU: no IPI ever needs it
                return;
            }

            var bootId = *(uint*)(response + 12);
            var reported = *(ulong*)(response + ResponseCount);
            var infos = *(byte***)(response + ResponseCpus);
            s_reported = (int)reported;
            s_count = reported > IHalSmp.MaxCpus ? IHalSmp.MaxCpus : (int)reported;
            for (var i = 0; i < s_count; i++)
            {
                var info = infos[i];
                s_cpus.Info[i] = (long)info;
                s_cpus.ProcessorUid[i] = *(uint*)info;
                s_cpus.HardwareId[i] = *(uint*)(info + InfoHardwareId);
                if (s_cpus.HardwareId[i] == bootId)
                    s_boot = i;
            }
        }

        public static ulong HardwareId(int index) => s_cpus.HardwareId[index];

        /// <summary>CPU <paramref name="index"/>'s ACPI processor UID (0 without ACPI), from Limine's processor_id.</summary>
        public static uint ProcessorUid(int index) => s_cpus.ProcessorUid[index];

        // The protocol: write extra_argument first, then publish goto_address with a release store or
        // stronger; the parked CPU reads it with acquire semantics and jumps.
        public static void Start(int index, CpuLocal* local)
        {
            var info = (byte*)s_cpus.Info[index];
            *(ulong*)(info + InfoExtraArgument) = (ulong)local;
            Interlocked.Exchange(ref *(long*)(info + InfoGotoAddress), (long)Instructions.ApEntryAddress());
        }

        // INIT and two SIPIs (Intel SDM vol. 3A, "MP Initialization Protocol") start a CPU in real mode at a page below 1 MiB. The first low frame gets a copy of
        // that code (Restart.S) with what it needs behind it, the second the root of a table that maps the kernel, and the first frame at its physical
        // address: CR3 is loaded while only 32 bits of it can be.
        public static bool TryPrepareRestarts(PlatformAccess* platform, PhysAddr kernelRoot, ulong lowFrames)
        {
            if (lowFrames == 0 || !X64Mmu.TryCreateUserRoot(kernelRoot, out var root)
                || X64Mmu.Map(root, new VirtAddr(lowFrames), new PhysAddr(lowFrames), PageFlags.Read | PageFlags.Execute, PageSize.Size4K) != MapResult.Mapped)
                return false;
            s_restartPage = lowFrames;
            s_restartCode = (byte*)(platform->DirectMapOffset + lowFrames);
            var from = (ulong*)(platform->DirectMapOffset + root.Value);
            var to = (ulong*)(platform->DirectMapOffset + lowFrames + PageBytes);
            for (var i = 0; i < PageBytes / sizeof(ulong); i++)
                to[i] = from[i];
            var code = (byte*)Instructions.CpuRestartCode();
            for (var i = 0; i < RestartDataOffset; i++)
                s_restartCode[i] = code[i];
            return true;
        }

        /// <summary>Whether a CPU can begin at <see cref="RestartVector"/>.</summary>
        public static bool CanRestart => s_restartPage != 0;

        public static uint RestartVector => (uint)s_restartPage;

        /// <summary>Has the CPU that wakes from sleep (#109) go on in dk_sleep, and returns where that is to leave its stack pointer.</summary>
        public static ulong* PrepareWaking()
        {
            PrepareEntry(0, null, Instructions.ContextResumeAddress());
            return &((CpuRestart*)(s_restartCode + RestartDataOffset))->StackTop;
        }

        public static bool TryRestart(int index, CpuLocal* local, ulong stackTop)
        {
            PrepareEntry(stackTop, local, Instructions.CpuRestartedAddress());
            s_cpus.Stopped[index] = 0;
            Interlocked.MemoryBarrier();

            var apicId = (uint)s_cpus.HardwareId[index];
            LocalApic.SendInit(apicId);
            Wait(InitMicroseconds);
            for (var i = 0; i < 2; i++)
            {
                LocalApic.SendStart(apicId, (byte)(s_restartPage / PageBytes));
                Wait(StartMicroseconds);
            }

            return true;
        }

        private static void PrepareEntry(ulong stackTop, CpuLocal* local, ulong next)
        {
            var data = (CpuRestart*)(s_restartCode + RestartDataOffset);
            data->Null = 0;
            data->Code = KernelCode;
            data->Data = KernelData;
            data->GdtLimit = 3 * sizeof(ulong) - 1;
            data->GdtBase = (uint)s_restartPage + RestartDataOffset;
            data->LongEntry = (uint)(s_restartPage + (Instructions.CpuRestartLongMode() - Instructions.CpuRestartCode()));
            data->LongSelector = 8;
            data->Cr3 = (uint)(s_restartPage + PageBytes);
            data->Cr4 = Cr4PhysicalAddressExtension | Cr4GlobalPages | Cr4Sse | Cr4SseExceptions;
            data->Efer = (uint)(Instructions.ReadMsr(MsrEfer) & ~EferLongModeActive);
            data->Cr0 = (uint)Instructions.ReadCr0();
            data->StackTop = stackTop;
            data->Local = (ulong)local;
            data->Continue = next;
        }

        public static void StopHere()
        {
            Volatile.Write(ref s_cpus.Stopped[Instructions.ReadCpuLocal()->Index], 1);
            X64Cpu.Halt();
        }

        // INIT reaches it wherever it is once it has nothing more to do.
        public static bool HasStopped(int index) => X64Cpu.LoadAcquire(ref s_cpus.Stopped[index]) != 0;

        private static void Wait(ulong microseconds)
        {
            var until = X64Timer.ReadClock() + X64Timer.ClockFrequency / 1_000_000 * microseconds;
            while (X64Timer.ReadClock() < until)
                Instructions.SpinWaitHint();
        }

        // Read by Restart.S at these places.
        [StructLayout(LayoutKind.Explicit)]
        private struct CpuRestart
        {
            [FieldOffset(0)] public ulong Null;             // the GDT, for the way into long mode only
            [FieldOffset(8)] public ulong Code;
            [FieldOffset(16)] public ulong Data;
            [FieldOffset(24)] public ushort GdtLimit;
            [FieldOffset(26)] public uint GdtBase;
            [FieldOffset(32)] public uint LongEntry;
            [FieldOffset(36)] public ushort LongSelector;
            [FieldOffset(40)] public uint Cr3;
            [FieldOffset(44)] public uint Cr4;
            [FieldOffset(48)] public uint Efer;
            [FieldOffset(52)] public uint Cr0;
            [FieldOffset(56)] public ulong StackTop;
            [FieldOffset(64)] public ulong Local;
            [FieldOffset(72)] public ulong Continue;
        }

        public static void SendIpi(int index) => X64Irq.SendIpi(s_cpus.HardwareId[index]);

        private struct CpuTable
        {
            public fixed ulong HardwareId[IHalSmp.MaxCpus];
            public fixed long Info[IHalSmp.MaxCpus];
            public fixed uint ProcessorUid[IHalSmp.MaxCpus];
            public fixed int Stopped[IHalSmp.MaxCpus];
        }
    }
}
