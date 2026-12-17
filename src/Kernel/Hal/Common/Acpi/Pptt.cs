using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Acpi
{
    /// <summary>
    /// The Processor Properties Topology Table (ACPI 6.2+, ACPICA <c>actbl2.h</c>; #25): processor hierarchy
    /// nodes (type 0) linked to their parents by byte offset from the table's start, the leaves carrying the
    /// ACPI processor UID that the MADT and Limine's MP response use, and cache nodes (type 1) referenced as
    /// private resources and chained by NextLevelOfCache. IDs are node offsets, unique; the kernel renumbers.
    /// </summary>
    internal readonly unsafe struct Pptt
    {
        public const uint Signature = 0x5454_5050;     // "PPTT"

        private const uint HeaderBytes = 36;
        private const byte TypeProcessor = 0;
        private const byte TypeCache = 1;
        private const uint ProcessorBytes = 20;
        private const uint CacheBytes = 24;
        private const uint FlagPhysicalPackage = 1u << 0;
        private const uint FlagIdValid = 1u << 1;
        private const uint FlagThread = 1u << 2;
        private const uint CacheSizeValid = 1u << 0;
        private const uint CacheTypeValid = 1u << 4;
        private const uint CacheLineValid = 1u << 6;
        private const int MaxDepth = 16;

        private readonly byte* _table;
        private readonly uint _length;

        private Pptt(byte* table, uint length)
        {
            _table = table;
            _length = length;
        }

        public static bool TryRead(byte* table, uint length, out Pptt pptt)
        {
            pptt = length >= HeaderBytes ? new Pptt(table, length) : default;
            return length >= HeaderBytes;
        }

        /// <summary>
        /// Fills the IDs and caches of the CPU whose ACPI processor UID is <paramref name="uid"/>: the leaf is a
        /// thread (its parent the core) or the core itself; the package is the nearest ancestor flagged as a
        /// physical package; the cluster is the core's parent when that is below the package. False when no
        /// leaf names the UID.
        /// </summary>
        public bool TryDescribe(uint uid, ref CpuPlace place)
        {
            if (!TryFindLeaf(uid, out var leaf))
                return false;

            var leafFlags = Read32(leaf + 4);
            var core = (leafFlags & FlagThread) != 0 ? Read32(leaf + 8) : leaf;
            if (!IsProcessor(core))
                return false;

            var package = 0u;
            var cluster = 0u;
            var coreParent = Read32(core + 8);
            var node = (leafFlags & FlagPhysicalPackage) != 0 ? leaf : core;
            for (var depth = 0; depth < MaxDepth && IsProcessor(node); depth++)
            {
                if ((Read32(node + 4) & FlagPhysicalPackage) != 0)
                {
                    package = node;
                    break;
                }

                node = Read32(node + 8);
            }

            if (package == 0)
                package = Root(core);
            cluster = coreParent != 0 && coreParent != package && (Read32(coreParent + 4) & FlagPhysicalPackage) == 0 ? coreParent : package;

            place.Package = package;
            place.Cluster = cluster;
            place.Core = core;
            place.Thread = (leafFlags & FlagThread) != 0 ? leaf : 0;
            place.LastLevelCache = package;
            place.Source = "PPTT";
            AddCaches(leaf, ref place);
            return true;
        }

        // The caches each node on the way up lists, nearest first, each followed by its NextLevelOfCache chain;
        // a cache already seen (shared, or reached twice) is skipped. The farthest one is the last level.
        private void AddCaches(uint leaf, ref CpuPlace place)
        {
            var seen = stackalloc uint[CpuPlace.MaxCaches * 2];
            var seenCount = 0;
            byte level = 0;
            var node = leaf;
            for (var depth = 0; depth < MaxDepth && IsProcessor(node); depth++)
            {
                var resources = Read32(node + 16);
                for (uint r = 0; r < resources && ProcessorBytes + 4 * r + 4 <= Read8(node + 1); r++)
                {
                    var cache = Read32(node + ProcessorBytes + 4 * r);
                    for (var hops = 0; hops < MaxDepth && IsCache(cache); hops++)
                    {
                        var already = false;
                        for (var i = 0; i < seenCount; i++)
                            already |= seen[i] == cache;
                        if (!already && seenCount < CpuPlace.MaxCaches * 2)
                        {
                            seen[seenCount++] = cache;
                            AddCache(cache, ++level, ref place);
                            place.LastLevelCache = cache;
                        }

                        cache = Read32(cache + 8);
                    }
                }

                node = Read32(node + 8);
            }
        }

        private void AddCache(uint cache, byte level, ref CpuPlace place)
        {
            var flags = Read32(cache + 4);
            var attributes = Read8(cache + 21);
            var kind = (attributes >> 2) & 0x3;
            byte type = (flags & CacheTypeValid) == 0 ? (byte)3 : kind == 0 ? (byte)1 : kind == 1 ? (byte)2 : (byte)3;
            var kib = (flags & CacheSizeValid) != 0 ? Read32(cache + 12) / 1024 : 0;
            var line = (flags & CacheLineValid) != 0 ? Read16(cache + 22) : (ushort)0;
            place.AddCache(level, type, kib, line, 0);
        }

        private bool TryFindLeaf(uint uid, out uint leaf)
        {
            for (var offset = HeaderBytes; offset + 2 <= _length;)
            {
                var length = Read8(offset + 1);
                if (length < 2 || offset + length > _length)
                    break;
                if (Read8(offset) == TypeProcessor && length >= ProcessorBytes
                    && (Read32(offset + 4) & FlagIdValid) != 0 && Read32(offset + 12) == uid && !HasChildren(offset))
                {
                    leaf = offset;
                    return true;
                }

                offset += length;
            }

            leaf = 0;
            return false;
        }

        // A node is a leaf when no processor node names it as parent (the leaf flag is ACPI 6.3+ only).
        private bool HasChildren(uint node)
        {
            for (var offset = HeaderBytes; offset + 2 <= _length;)
            {
                var length = Read8(offset + 1);
                if (length < 2 || offset + length > _length)
                    break;
                if (Read8(offset) == TypeProcessor && length >= ProcessorBytes && Read32(offset + 8) == node)
                    return true;
                offset += length;
            }

            return false;
        }

        private uint Root(uint node)
        {
            for (var depth = 0; depth < MaxDepth; depth++)
            {
                var parent = Read32(node + 8);
                if (!IsProcessor(parent))
                    return node;
                node = parent;
            }

            return node;
        }

        private bool IsProcessor(uint offset) =>
            offset >= HeaderBytes && offset + ProcessorBytes <= _length && Read8(offset) == TypeProcessor;

        private bool IsCache(uint offset) =>
            offset >= HeaderBytes && offset + CacheBytes <= _length && Read8(offset) == TypeCache;

        private byte Read8(uint offset) => _table[offset];

        private ushort Read16(uint offset) => LittleEndian.ReadUInt16(_table + offset);

        private uint Read32(uint offset) => LittleEndian.ReadUInt32(_table + offset);
    }
}
