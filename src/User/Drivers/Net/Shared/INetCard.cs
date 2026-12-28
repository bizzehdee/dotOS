#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Net
{
    /// <summary>How a look at a card went.</summary>
    internal enum NetProgress
    {
        /// <summary>There is nothing more to do until its next interrupt.</summary>
        Idle,

        /// <summary>There may be more to do at once.</summary>
        More,

        /// <summary>It broke its rules or stopped, and has to be started again.</summary>
        Broken,
    }

    /// <summary>A network card as its driver sees it (#87), for <see cref="NetWorker"/>, whose thread alone calls it.</summary>
    internal interface INetCard
    {
        /// <summary>The first byte in the lowest, as <see cref="INetDevice.Open"/> gives it. This and the next two stay as they are.</summary>
        ulong Address { get; }

        int Mtu { get; }

        NetOffloads Offloads { get; }

        /// <summary>Frames that the card has been given and has not said to be sent.</summary>
        int Unsent { get; }

        /// <summary>Resets the card and sets it up again; what it was sending is lost.</summary>
        Status Restart();

        /// <summary>Gives the card what is to be sent, as far as it has room, and takes from it what arrived.</summary>
        NetProgress Move(NetSession session);

        /// <summary>Once this returns the card uses none of the driver's memory.</summary>
        void Stop();
    }
}
