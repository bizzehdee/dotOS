namespace System
{
    public static class Buffer
    {
        // ILC calls this for copies of memory that holds object references. The kernel has no GC (plan D4),
        // so no write barrier is needed and a plain move is correct.
        internal static void BulkMoveWithWriteBarrier(ref byte destination, ref byte source, nuint byteCount)
            => SpanHelpers.Memmove(ref destination, ref source, byteCount);
    }
}
