namespace DotKernel.Hal.RiscV64
{
    // The Supervisor Binary Interface calls the kernel makes into OpenSBI (or other M-mode firmware).
    // Extension and function IDs are from the SBI specification v3.0, "Base Extension", "Debug Console
    // Extension" (which names the legacy console putchar it replaces, EID 0x01) and "Timer Extension".
    internal static unsafe class Sbi
    {
        public const ulong ExtensionBase = 0x10;
        public const ulong ExtensionDebugConsole = 0x4442434E;     // "DBCN"
        public const ulong ExtensionLegacyConsolePutchar = 0x01;
        public const ulong ExtensionTimer = 0x54494D45;            // "TIME"
        public const ulong ExtensionIpi = 0x735049;                // "sPI"

        public const ulong ExtensionHartState = 0x48534D;          // "HSM"

        private const ulong BaseProbeExtension = 3;
        private const ulong BaseMachineVendorId = 4;
        private const ulong BaseMachineArchitectureId = 5;
        private const ulong BaseMachineImplementationId = 6;
        private const ulong DebugConsoleWriteByte = 2;
        private const ulong TimerSetTimer = 0;

        public static bool ProbeExtension(ulong extension) =>
            Call(ExtensionBase, BaseProbeExtension, extension, out var available) && available != 0;

        public static ulong MachineVendorId() => Value(BaseMachineVendorId);

        public static ulong MachineArchitectureId() => Value(BaseMachineArchitectureId);

        public static ulong MachineImplementationId() => Value(BaseMachineImplementationId);

        public static void DebugConsoleWrite(byte value) => Call(ExtensionDebugConsole, DebugConsoleWriteByte, value, out _);

        // Arms the supervisor timer for an absolute time value; a time in the future also clears a
        // pending timer interrupt, and the maximum value stops it.
        public static void SetTimer(ulong time) => Call(ExtensionTimer, TimerSetTimer, time, out _);

        /// <summary>sbi_send_ipi(hart_mask = 1, hart_mask_base = hart): a supervisor software interrupt on that hart.</summary>
        public static void SendIpi(ulong hartId)
        {
            ulong result = 0;
            Instructions.SbiCall(ExtensionIpi, 0, 1, hartId, &result);
        }

        /// <summary>sbi_hart_start: the hart begins at the physical address <paramref name="entry"/> with paging off and <paramref name="value"/> in a1.</summary>
        public static bool StartHart(ulong hartId, ulong entry, ulong value) => Instructions.SbiStartHart(ExtensionHartState, hartId, entry, value) == 0;

        /// <summary>sbi_hart_stop, with interrupts masked: comes back only when it fails.</summary>
        public static void StopHart() => Call(ExtensionHartState, 1, 0, out _);

        /// <summary>sbi_hart_get_status says STOPPED.</summary>
        public static bool IsHartStopped(ulong hartId) => Call(ExtensionHartState, 2, hartId, out var state) && state == 1;

        /// <summary>sbi_hart_suspend's type for the state that every implementation with the function has.</summary>
        public const uint DefaultRetentiveSuspend = 0;

        /// <summary>sbi_hart_suspend into a state that keeps the registers: it returns when an interrupt is pending, masked or not.</summary>
        public static void SuspendHart(uint type) => Call(ExtensionHartState, 3, type, out _);

        // The legacy extensions return a plain value in a0, not sbiret, so the result is ignored.
        public static void LegacyConsolePutchar(byte value) => Call(ExtensionLegacyConsolePutchar, 0, value, out _);

        // A Base extension value; 0, which the spec allows for every ID, if the call fails.
        private static ulong Value(ulong function) => Call(ExtensionBase, function, 0, out var value) ? value : 0;

        private static bool Call(ulong extension, ulong function, ulong argument, out ulong value)
        {
            ulong result = 0;
            var error = Instructions.SbiCall(extension, function, argument, 0, &result);
            value = result;
            return error == 0;
        }
    }
}
