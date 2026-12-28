#nullable enable
using DotKernel.Abi;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>What a controller's code needs of the system around it (#82).</summary>
    internal interface IXhciHost
    {
        /// <summary>Memory of so many bytes from the start of a page, below 4 GiB when <paramref name="isLow"/>; null when there is none.</summary>
        DmaBuffer? Allocate(int bytes, bool isLow);

        ulong Milliseconds { get; }

        void Log(string line);

        /// <summary>The controller has given up all memory it had: only now may it use any.</summary>
        void WasReset();

        /// <summary>From any thread: the worker, which waits for the controller's interrupt, is to look at once.</summary>
        void Wake();

        /// <summary>There is an interface for a driver, chosen by <paramref name="matchKeys"/>, one per line.</summary>
        Status Report(string matchKeys, UsbSession session, out ulong child);

        /// <summary>One that was reported is gone.</summary>
        void Remove(ulong child);
    }
}
