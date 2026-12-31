using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    /// <summary>
    /// The BCM2835's watchdog (#131), which restarts a Raspberry Pi 3 or Zero 2 W, and as good as turns it off: they have no PSCI. The firmware runs again
    /// either way, and halts when it finds its own mark for that. Broadcom's manual leaves these registers out; <c>research/index.md</c> says where they are from.
    /// </summary>
    internal static unsafe class BroadcomWatchdog
    {
        public const ulong Bytes = 0x28;

        private const ulong ResetControl = 0x1C;
        private const ulong ResetStatus = 0x20;
        private const ulong Watchdog = 0x24;
        private const uint Password = 0x5A00_0000;              // in the highest byte of all that is written
        private const uint ValueMask = 0x00FF_FFFF;
        private const uint WhatToDoMask = 0x30;
        private const uint FullReset = 0x20;
        private const uint Halt = 0x555;                        // partition 63, spread over the even bits
        private const uint Ticks = 10;                          // of 16 microseconds
        private const int WaitLimit = 1_000_000;                // reads of a register: far longer than that takes

        private static ulong s_registers;

        /// <summary>Finds and keeps it while the kernel starts, so that no driver gets it and it needs no memory when it is used.</summary>
        public static void Initialise(PlatformAccess* platform)
        {
            if (platform->HasDeviceTree && platform->DeviceTree.TryFindRegisters("brcm,bcm2835-pm", 0, out _, out var address, out var size) && size >= Bytes)
                s_registers = platform->MapDevice(new PhysAddr(address), Bytes).Value;
        }

        /// <summary>Restarts the machine, and returns only when there is no such watchdog or it did not do it.</summary>
        public static void Restart()
        {
            if (s_registers == 0)
                return;
            Fire(s_registers);
            for (var i = 0; i < WaitLimit; i++)
                Read(s_registers + Watchdog);
        }

        /// <summary>The same, and the firmware does not start the system again.</summary>
        public static void PowerOff()
        {
            if (s_registers == 0)
                return;
            MarkHalt(s_registers);
            Restart();
        }

        private static void MarkHalt(ulong registers) => Write(registers + ResetStatus, Read(registers + ResetStatus) | Halt);

        private static void Fire(ulong registers)
        {
            Write(registers + Watchdog, Ticks);
            Write(registers + ResetControl, (Read(registers + ResetControl) & ~WhatToDoMask) | FullReset);
        }

        private static uint Read(ulong address) => Instructions.MmioRead32((nuint)address);

        private static void Write(ulong address, uint value) => Instructions.MmioWrite32((nuint)address, Password | (value & ValueMask));
    }
}
