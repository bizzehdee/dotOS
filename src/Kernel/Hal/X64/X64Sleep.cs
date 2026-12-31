using System.Runtime;
using System.Runtime.InteropServices;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// ACPI's S3 (#109; ACPI 6.x, "Waking and Sleeping"): memory stays, and everything else forgets. The firmware sends the CPU that wakes to the waking
    /// vector in real mode, as a SIPI does, so the way back is that of a CPU that starts again (Restart.S), onto the stack it left. Then this puts back
    /// what belongs to the kernel. On the boot CPU, while it is the only one, with interrupts masked.
    /// </summary>
    internal static unsafe class X64Sleep
    {
        private const uint FacsSignature = 0x5343_4146;         // "FACS"
        private const int FacsLength = 4;
        private const int FacsVector = 12;
        private const int FacsExtendedVector = 24;
        private const int FacsVersion = 32;
        private const ushort HasWoken = 1 << 15;                // WAK_STS of the PM1 status registers
        private const int WaitLimit = 1_000_000;                // a second or so
        private const ushort SlowPort = 0x64;

        private static GenericAddress s_controlA;
        private static GenericAddress s_controlB;
        private static bool s_hasB;
        private static byte s_typeA;
        private static byte s_typeB;
        private static ulong s_directMap;
        private static int s_stayedAwake;

        public static SleepResult Sleep(PlatformAccess* platform, byte typeA, byte typeB)
        {
            if (platform == null || !platform->HasAcpi || !X64Smp.CanRestart || !X64Irq.CanSave || !platform->Acpi.TryFind(Fadt.Signature, out var table, out var length)
                || !Fadt.TryReadControl(table, length, false, out s_controlA) || !Fadt.TryReadStatus(table, length, false, out var statusA))
                return SleepResult.NotPossible;
            s_hasB = Fadt.TryReadControl(table, length, true, out s_controlB);
            var hasStatusB = Fadt.TryReadStatus(table, length, true, out var statusB);
            s_typeA = typeA;
            s_typeB = typeB;
            s_directMap = platform->DirectMapOffset;

            var physical = Fadt.ReadFacs(table, length);
            var facs = (byte*)(s_directMap + physical);
            if (physical == 0 || physical % 64 != 0
                || LittleEndian.ReadUInt32(facs) != FacsSignature || LittleEndian.ReadUInt32(facs + FacsLength) < FacsExtendedVector + 8)
                return SleepResult.NotPossible;

            var tables = Instructions.ReadCr3();
            var threadPointer = Instructions.ReadFsBase();
            var local = Instructions.ReadCpuLocal();
            X64Irq.Save();
            Com1Console.Save();

            // The extended vector is for firmware that enters in protected mode, and 0 turns that off.
            *(uint*)(facs + FacsVector) = X64Smp.RestartVector;
            if (facs[FacsVersion] >= 1)
                *(ulong*)(facs + FacsExtendedVector) = 0;
            // One left from the last time would wake it at once. Writing 1 clears it.
            WriteRegister(statusA, HasWoken);
            if (hasStatusB)
                WriteRegister(statusB, HasWoken);

            var clock = X64Timer.ReadClock();
            s_stayedAwake = 0;
            Instructions.Sleep(X64Smp.PrepareWaking());
            *(uint*)(facs + FacsVector) = 0;
            if (X64Cpu.LoadAcquire(ref s_stayedAwake) != 0)
                return SleepResult.DidNotSleep;

            // As for a CPU that starts, up to the user's own part of it.
            X64Cpu.EnableFeatures();
            X64Cpu.GuardSpeculation(platform);
            X64Mmu.InitialiseCpu();
            Instructions.SwitchPageTables(tables);
            Instructions.SetCpuLocal(local);
            X64Trap.RestoreBootCpu();
            X64Syscall.InitialiseCpu();
            Instructions.WriteFsBase(threadPointer);
            Com1Console.Restore();
            X64Irq.Restore();
            X64Timer.Restore(clock);
            WriteRegister(statusA, HasWoken);
            if (hasStatusB)
                WriteRegister(statusB, HasWoken);
            return SleepResult.Woken;
        }

        // From dk_sleep, once the registers are saved and the caches written back. It returns when the machine stays awake.
        [UnmanagedCallersOnly(EntryPoint = "dk_sleep_now")]
        private static void SleepNow()
        {
            for (var step = 0; step < 2; step++)
            {
                Control(s_controlA, s_typeA, step == 1);
                if (s_hasB)
                    Control(s_controlB, s_typeB, step == 1);
            }

            for (var i = 0; i < WaitLimit; i++)
                Instructions.InByte(SlowPort);
            System.Threading.Volatile.Write(ref s_stayedAwake, 1);
            // Not later, when nobody expects it.
            Control(s_controlA, s_typeA, false);
            if (s_hasB)
                Control(s_controlB, s_typeB, false);
        }

        private static void Control(GenericAddress register, byte type, bool isEnabled) =>
            WriteRegister(register, SleepControl.With(ReadRegister(register), type, isEnabled));

        private static ushort ReadRegister(GenericAddress register) => register.Space == GenericAddress.SpaceSystemIo
            ? Instructions.InWord((ushort)register.Address)
            : System.Threading.Volatile.Read(ref *(ushort*)(s_directMap + register.Address));

        private static void WriteRegister(GenericAddress register, ushort value)
        {
            if (register.Space == GenericAddress.SpaceSystemIo)
                Instructions.OutWord((ushort)register.Address, value);
            else
                System.Threading.Volatile.Write(ref *(ushort*)(s_directMap + register.Address), value);
        }
    }
}
