namespace DotKernel.Hal.Acpi
{
    /// <summary>A PM1 control register's bits for a sleep (#79; ACPI 6.x, "PM1 Control Registers"). The others are kept as they are.</summary>
    internal static class SleepControl
    {
        private const int TypeShift = 10;
        private const int TypeMask = 0b111 << TypeShift;
        private const int Enable = 1 << 13;

        public static ushort With(ushort current, byte type, bool isEnabled) =>
            (ushort)((current & ~(TypeMask | Enable)) | ((type << TypeShift) & TypeMask) | (isEnabled ? Enable : 0));
    }
}
