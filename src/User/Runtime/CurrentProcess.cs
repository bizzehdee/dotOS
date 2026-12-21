namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The process this code runs in (#56). Returning from Main ends only the main thread, and a process lasts while any of
    /// its threads does; a program whose helper threads wait for ever (a subsystem's) ends with <see cref="Exit"/>, as a
    /// .NET program does with Environment.Exit.
    /// </summary>
    public static class CurrentProcess
    {
        /// <summary>Ends every thread of the process; its exit code is <paramref name="code"/>.</summary>
        public static void Exit(int code) => Syscalls.ProcessExit((ulong)(uint)code);
    }
}
