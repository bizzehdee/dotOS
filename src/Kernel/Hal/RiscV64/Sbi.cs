namespace DotKernel.Hal.RiscV64
{
    // The Supervisor Binary Interface calls the kernel makes into OpenSBI (or other M-mode firmware).
    // Extension and function IDs are from the SBI specification v3.0, "Base Extension" and "Debug
    // Console Extension"; the latter names the legacy console putchar it replaces (EID 0x01).
    internal static unsafe class Sbi
    {
        public const ulong ExtensionBase = 0x10;
        public const ulong ExtensionDebugConsole = 0x4442434E;     // "DBCN"
        public const ulong ExtensionLegacyConsolePutchar = 0x01;

        private const ulong BaseProbeExtension = 3;
        private const ulong BaseMachineVendorId = 4;
        private const ulong BaseMachineArchitectureId = 5;
        private const ulong BaseMachineImplementationId = 6;
        private const ulong DebugConsoleWriteByte = 2;

        public static bool ProbeExtension(ulong extension) =>
            Call(ExtensionBase, BaseProbeExtension, extension, out var available) && available != 0;

        public static ulong MachineVendorId() => Value(BaseMachineVendorId);

        public static ulong MachineArchitectureId() => Value(BaseMachineArchitectureId);

        public static ulong MachineImplementationId() => Value(BaseMachineImplementationId);

        public static void DebugConsoleWrite(byte value) => Call(ExtensionDebugConsole, DebugConsoleWriteByte, value, out _);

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
