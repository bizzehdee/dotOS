namespace DotKernel.Core.Debug
{
    /// <summary>
    /// One thread's log text up to its line end (#24): KernelLog appends here and writes the whole line under
    /// the console lock, so lines from several CPUs never interleave.
    /// </summary>
    internal unsafe struct LogLine
    {
        public const int Capacity = 200;

        public int Length;
        public fixed byte Bytes[Capacity];
    }
}
