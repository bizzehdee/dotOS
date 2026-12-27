namespace DotKernel.Core.Debug
{
    /// <summary>
    /// One thread's log text up to its line end (#24): KernelLog appends here and writes the whole line under
    /// the console lock, so lines from several CPUs never interleave.
    /// </summary>
    internal unsafe struct LogLine
    {
        /// <summary>
        /// Room for the longest line a program can have written (#172, DebugPrint): <c>user </c>, a process's name, <c>: </c>, the text and CR LF. A
        /// longer one goes out in parts, and another line may come between them.
        /// </summary>
        public const int Capacity = 5 + Threading.ProcessCalls.MaxNameLength + 2 + (int)Syscalls.SyscallDispatcher.MaxDebugPrint + 2;

        public int Length;
        public fixed byte Bytes[Capacity];
    }
}
