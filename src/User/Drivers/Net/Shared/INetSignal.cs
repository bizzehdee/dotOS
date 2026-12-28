#nullable enable

namespace DotKernel.Drivers.Net
{
    /// <summary>What wakes the thread of a card (#87): a PCI card's interrupt, or the end of a USB transfer, and the client's calls.</summary>
    internal interface INetSignal
    {
        /// <summary>Whether the card wakes it. Otherwise it is looked at often.</summary>
        bool HasInterrupt { get; }

        /// <summary>At most so many milliseconds; false once there is nothing more to wait for.</summary>
        bool Wait(int milliseconds);

        /// <summary>From any thread.</summary>
        void Wake();

        /// <summary>From any thread: the card's one is to end, and does not wait for the card any more.</summary>
        void Cancel();

        /// <summary>Once no thread uses it.</summary>
        void Close();
    }
}
