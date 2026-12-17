namespace DotKernel.Hal.Contracts
{
    /// <summary>A kernel stack's bounds, <c>[Low, High)</c>; empty (both 0) when an address is on no known stack.</summary>
    internal readonly struct StackRange
    {
        public StackRange(ulong low, ulong high)
        {
            Low = low;
            High = high;
        }

        public ulong Low { get; }

        public ulong High { get; }

        public bool IsEmpty => High == 0;
    }
}
