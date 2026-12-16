namespace DotKernel.Core.Debug
{
    // Text output on the early serial console, for boot messages and panics. Writes lines ending in
    // CR LF and replaces anything outside ASCII with '?', since the console is a plain serial port.
    internal static class KernelLog
    {
        public static void WriteLine(string text)
        {
            Write(text);
            WriteLine();
        }

        public static void WriteLine()
        {
            HalPlatform.ConsoleWrite((byte)'\r');
            HalPlatform.ConsoleWrite((byte)'\n');
        }

        public static void Write(string text)
        {
            for (var i = 0; i < text.Length; i++)
                HalPlatform.ConsoleWrite(text[i] < 0x80 ? (byte)text[i] : (byte)'?');
        }
    }
}
