namespace Internal.Runtime.CompilerHelpers
{
    // ILC's generated entry point (__managed__Main, for an image built without --nativelib) looks these up by name
    // (dotnet/runtime v11.0.1, StartupCodeMainMethod.cs): it passes its argc and argv to InitializeCommandLineArgs, and,
    // when Main takes a string[], calls GetMainMethodArguments for it. The user runtime (#42) passes the kernel's
    // argument string split at spaces, ASCII, NUL-terminated, with an empty argv[0] standing for the program, as C does;
    // .NET leaves the program out of Main's arguments. The kernel is built with --nativelib and never uses this.
    internal static unsafe class StartupCodeHelpers
    {
        private static int s_argc;
        private static sbyte** s_argv;

        internal static void InitializeCommandLineArgs(int argc, sbyte** argv)
        {
            s_argc = argc;
            s_argv = argv;
        }

        internal static string[] GetMainMethodArguments()
        {
            var count = s_argc > 1 ? s_argc - 1 : 0;
            var arguments = new string[count];
            for (var i = 0; i < count; i++)
                arguments[i] = FromAscii(s_argv[i + 1]);
            return arguments;
        }

        private static string FromAscii(sbyte* text)
        {
            var length = 0;
            while (text[length] != 0)
                length++;
            var result = new string('\0', length);
            fixed (char* characters = result)
            {
                for (var i = 0; i < length; i++)
                    characters[i] = (char)(byte)text[i];
            }

            return result;
        }
    }
}
