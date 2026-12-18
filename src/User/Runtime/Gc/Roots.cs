using DotKernel.Core.Rt;

namespace DotKernel.User.Runtime.Gc
{
    /// <summary>
    /// The image's own roots (#43): every GC static base, through ReadyToRun section 201's cells, and every object in the
    /// frozen-object region (section 206) that holds references, since a preinitialized array can be given heap
    /// references at run time. Neither lives in the heap, so their fields are marked rather than the objects.
    /// </summary>
    internal static unsafe class Roots
    {
        private const int GcStaticRegionSection = 201;
        private const int FrozenObjectRegionSection = 206;
        private const ulong UninitializedFlag = 1;

        private static byte* s_statics;
        private static uint s_staticsLength;
        private static byte* s_frozen;
        private static uint s_frozenLength;

        public static void Initialise(byte* header)
        {
            ReadyToRunHeader.TryFindSection(header, GcStaticRegionSection, out s_statics, out s_staticsLength);
            ReadyToRunHeader.TryFindSection(header, FrozenObjectRegionSection, out s_frozen, out s_frozenLength);
            if (!FrozenRegionWalks())
                RuntimeFailure.Now("the frozen-object region is not laid out as the collector reads it");
        }

        /// <summary>Marks everything the GC static bases and the frozen objects refer to.</summary>
        public static void MarkImage(GcHeap* heap)
        {
            for (uint offset = 0; offset + 4 <= s_staticsLength; offset += 4)
            {
                var cell = s_statics + offset + *(int*)(s_statics + offset);
                var value = *(ulong*)cell;
                if (value == 0 || (value & UninitializedFlag) != 0)
                    continue;
                if (heap->FindObject(value, out _))
                    heap->Mark(value);
                else
                    heap->MarkFieldsOf(value);
            }

            var end = s_frozen + s_frozenLength;
            for (var cursor = s_frozen; cursor + 2 * GcDesc.HeaderBytes <= end; cursor += GcDesc.ObjectBytes(cursor + GcDesc.HeaderBytes))
            {
                var obj = cursor + GcDesc.HeaderBytes;
                if (*(ulong*)obj == 0)
                    break;
                heap->MarkFieldsOf((ulong)obj);
            }
        }

        // Each frozen object is its 8-byte header, then its contents, one after another (FrozenObjectNode.cs), and the
        // region's end is padded with zeros (8 bytes in the images seen): the walk must reach the padding or the end
        // exactly, and the padding must be all zero.
        private static bool FrozenRegionWalks()
        {
            var cursor = s_frozen;
            var end = s_frozen + s_frozenLength;
            while (cursor + 2 * GcDesc.HeaderBytes <= end && *(ulong*)(cursor + GcDesc.HeaderBytes) != 0)
                cursor += GcDesc.ObjectBytes(cursor + GcDesc.HeaderBytes);
            if (cursor > end)
                return false;
            for (; cursor < end; cursor++)
            {
                if (*cursor != 0)
                    return false;
            }

            return true;
        }
    }
}
