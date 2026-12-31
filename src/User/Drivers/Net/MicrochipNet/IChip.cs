#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.Drivers.Net.MicrochipNet
{
    /// <summary>What the two chips do each in its own way (#134). Everything else is in <see cref="MicrochipCard"/>.</summary>
    internal interface IChip
    {
        Phy Phy { get; }

        FrameLayout Layout { get; }

        /// <summary>Bytes to ask for at once: as many as the chip sends before it ends a transfer.</summary>
        int ReadBytes { get; }

        /// <summary>The registers for the memory that a board may have beside the chip.</summary>
        uint MemoryCommand { get; }

        /// <summary>Resets it and sets it up; without a link nothing goes through yet.</summary>
        Status Start(ulong address);

        /// <summary>The link came, went or became another.</summary>
        Status Follow(LinkState link);

        /// <summary>Of a frame to be sent: the eight bytes in front of it.</summary>
        void WriteHead(Span<byte> head, int length);
    }
}
