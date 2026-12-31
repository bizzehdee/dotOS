using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    /// <summary>
    /// The interrupt controllers of the Raspberry Pi 3 and Zero 2 W (#130), which have no GIC. The BCM2836's, one part for each CPU, has its timer,
    /// its mailboxes and one line for everything from the BCM2835's, which has the devices ("Quad-A7 control", rev. 3.4, chapter 4; "BCM2835 ARM
    /// Peripherals", chapter 7). A device's number here is its bank times 32 plus its bit, as in the two cells of
    /// a device tree's <c>interrupts</c> (dt-bindings, <c>brcm,bcm2835-armctrl-ic</c>). Every one is a level, and is masked by its own bit.
    /// </summary>
    internal static unsafe class BroadcomIrq
    {
        public const uint InputCount = 72;

        /// <summary>What <see cref="Arm64Irq"/> calls the interrupts of this CPU alone: as a GIC has them, before the devices'.</summary>
        public const uint Ipi = 1u << 16;
        public const uint Timer = Ipi + 1;
        public const uint Spurious = Ipi + 2;

        public const ulong LocalBytes = 0x100;
        public const ulong ArmControlBytes = 0x28;

        private const ulong DeviceRouting = 0x0C;               // to which CPU: 0 is the IRQ of the first
        private const ulong TimerControl = 0x40;                // and so on, 4 bytes for each CPU
        private const ulong MailboxControl = 0x50;
        private const ulong Source = 0x60;
        private const ulong MailboxSet = 0x80;                  // 16 bytes for each CPU, 4 for each mailbox
        private const ulong MailboxClear = 0xC0;
        private const uint VirtualTimer = 1 << 3;               // in both
        private const uint Mailbox0 = 1 << 0;
        private const uint SourceMailbox0 = 1 << 4;
        private const uint SourceDevices = 1 << 8;

        private const ulong Pending = 0x00;                     // the basic one, which also says whether 1 and 2 have any; then those
        private const ulong FastControl = 0x0C;
        private const ulong Enable = 0x10;                      // 1, 2 and basic
        private const ulong DisableOffset = 0x0C;               // from an enable register to its disable register
        private const uint BasicOwn = 0xFF;
        private const uint All = 0xFFFF_FFFF;

        private static ulong s_local;
        private static ulong s_devices;

        /// <summary>Which CPU this is to the controller: 0 to 3.</summary>
        private static ulong Self => Instructions.ReadMpidr() & 3;

        public static bool TryInitialise(PlatformAccess* platform)
        {
            if (!platform->HasDeviceTree)
                return false;
            var tree = platform->DeviceTree;
            if (!tree.TryFindRegisters("brcm,bcm2836-l1-intc", 0, out _, out var local, out _)
                || !tree.TryFindRegisters("brcm,bcm2836-armctrl-ic", 0, out _, out var devices, out _))
                return false;
            s_local = platform->MapDevice(new PhysAddr(local), LocalBytes).Value;
            s_devices = platform->MapDevice(new PhysAddr(devices), ArmControlBytes).Value;

            Write(s_devices + FastControl, 0);
            for (var bank = 0u; bank < 3; bank++)
                Write(EnableRegister(bank) + DisableOffset, All);
            Write(s_local + DeviceRouting, (uint)Self);
            InitialiseCpu();
            return true;
        }

        public static void InitialiseCpu()
        {
            Write(s_local + TimerControl + Self * 4, 0);
            Write(s_local + MailboxClear + Self * 16, All);
            Write(s_local + MailboxControl + Self * 4, Mailbox0);
        }

        public static void LeaveCpu()
        {
            Write(s_local + TimerControl + Self * 4, 0);
            Write(s_local + MailboxControl + Self * 4, 0);
        }

        public static void EnableTimerOnThisCpu() => Write(s_local + TimerControl + Self * 4, VirtualTimer);

        public static void SendIpi(ulong mpidr)
        {
            // What the other CPU is to see was written before.
            Instructions.DataSynchronizationBarrierSystem();
            Write(s_local + MailboxSet + (mpidr & 3) * 16, 1);
        }

        public static bool TryEnable(uint number)
        {
            if (number is not (< 8 or >= 32 and < 96))
                return false;
            Write(EnableRegister(number / 32), 1u << (int)(number % 32));
            return true;
        }

        public static void Disable(uint number)
        {
            Write(EnableRegister(number / 32) + DisableOffset, 1u << (int)(number % 32));
            // Before the CPU takes interrupts again, or it would take this one.
            Instructions.DataSynchronizationBarrierSystem();
        }

        /// <summary>The number of what interrupted this CPU.</summary>
        public static uint Acknowledge()
        {
            var source = Read(s_local + Source + Self * 4);
            if ((source & SourceMailbox0) != 0)
            {
                // Before what it is about is looked at: one that comes after that interrupts again.
                Write(s_local + MailboxClear + Self * 16, All);
                Instructions.DataSynchronizationBarrierSystem();
                return Ipi;
            }

            if ((source & VirtualTimer) != 0)
                return Timer;
            if ((source & SourceDevices) == 0)
                return Spurious;
            var basic = Read(s_devices + Pending) & BasicOwn;
            if (basic != 0)
                return Lowest(basic);
            for (var bank = 1u; bank < 3; bank++)
            {
                var pending = Read(s_devices + Pending + bank * 4);
                if (pending != 0)
                    return bank * 32 + Lowest(pending);
            }

            return Spurious;
        }

        // Banks 1 and 2 are first there, and the basic one last.
        private static ulong EnableRegister(uint bank) => s_devices + Enable + (bank == 0 ? 8 : (bank - 1) * 4);

        private static uint Lowest(uint bits)
        {
            var bit = 0u;
            while ((bits & (1u << (int)bit)) == 0)
                bit++;
            return bit;
        }

        private static uint Read(ulong address) => Instructions.MmioRead32((nuint)address);

        private static void Write(ulong address, uint value) => Instructions.MmioWrite32((nuint)address, value);
    }
}
