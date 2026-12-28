#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Block
{
    /// <summary>
    /// A disk as its driver sees it (#70), for <see cref="BlockRequests"/> to serve. One request at a time, under
    /// <see cref="Gate"/>: its data passes through <see cref="Data"/>, the driver's own memory.
    /// </summary>
    internal interface IDisk
    {
        ulong Blocks { get; }

        /// <summary>A power of 2, <see cref="DiskLimits.LeastBlockBytes"/> to <see cref="DiskLimits.MostBlockBytes"/>.</summary>
        uint BlockBytes { get; }

        /// <summary>The most one request moves; that many blocks fit in <see cref="Data"/>.</summary>
        uint MaxBlocks { get; }

        bool IsReadOnly { get; }

        Span<byte> Data { get; }

        /// <summary>Held by whoever uses <see cref="Data"/> or the device; disks that share them share it.</summary>
        Gate Gate { get; }

        /// <summary>Into <see cref="Data"/>, which holds exactly the blocks asked for only after Ok.</summary>
        Status Read(ulong block, uint count);

        /// <summary>From <see cref="Data"/>.</summary>
        Status Write(ulong block, uint count);

        Status Flush();

        /// <summary>Ends the wait of a request in progress, and of any later one, with <see cref="Status.DeviceRemoved"/>. Needs no gate.</summary>
        void Cancel();
    }

    internal static class DiskLimits
    {
        public const uint LeastBlockBytes = 512;
        public const uint MostBlockBytes = 4096;

        /// <summary>For a read or write. A disk that has to spin up first can take most of it.</summary>
        public const int RequestMilliseconds = 30_000;

        /// <summary>For a flush, which can have a whole cache to write.</summary>
        public const int FlushMilliseconds = 60_000;

        public static bool IsBlockSize(uint bytes) => bytes >= LeastBlockBytes && bytes <= MostBlockBytes && (bytes & (bytes - 1)) == 0;
    }
}
