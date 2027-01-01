#nullable disable
namespace DotKernel.Core.Caps
{
    /// <summary>A process's memory as its creator asks for it (#257), in bytes: see <see cref="Quota"/>.</summary>
    internal readonly struct MemoryTerms
    {
        public MemoryTerms(ulong limit, ulong guaranteed, ulong headroom)
        {
            Limit = limit;
            Guaranteed = guaranteed;
            Headroom = headroom;
        }

        /// <summary>The most that it may use.</summary>
        public ulong Limit { get; }

        /// <summary>What is set aside for its own use.</summary>
        public ulong Guaranteed { get; }

        /// <summary>What it leaves free when it takes more than that.</summary>
        public ulong Headroom { get; }
    }
}
