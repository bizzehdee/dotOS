namespace DotOS.Interfaces
{
    /// <summary>What Desktop signals to Software (#98), with a notification that Init gave both. Not one of <see cref="IAppDisplay"/>'s bits, as a window has the same one.</summary>
    public static class SoftwareSignals
    {
        /// <summary>The person wants to see its window.</summary>
        public const ulong ShowBit = 1 << 10;
    }
}
