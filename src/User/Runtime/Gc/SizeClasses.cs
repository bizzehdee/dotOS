namespace DotOS.User.Runtime.Gc
{
    /// <summary>
    /// The small-object size classes (#43): 32 block sizes from 16 to 8,192 bytes, header included, each a multiple of
    /// 16, spaced about a quarter apart so no more than about 20% of a block is wasted beyond 128 bytes. Larger objects are
    /// large objects. Pure: compiled into the user runtime and into tests/Host.
    /// </summary>
    internal static class SizeClasses
    {
        public const int Count = 32;
        public const ulong MaxSmall = 8192;

        public static uint BlockBytes(int sizeClass) => sizeClass switch
        {
            0 => 16, 1 => 32, 2 => 48, 3 => 64, 4 => 80, 5 => 96, 6 => 112, 7 => 128,
            8 => 160, 9 => 192, 10 => 224, 11 => 256, 12 => 320, 13 => 384, 14 => 448, 15 => 512,
            16 => 640, 17 => 768, 18 => 896, 19 => 1024, 20 => 1280, 21 => 1536, 22 => 1792, 23 => 2048,
            24 => 2560, 25 => 3072, 26 => 3584, 27 => 4096, 28 => 5120, 29 => 6144, 30 => 7168, _ => 8192,
        };

        /// <summary>The smallest class whose blocks hold <paramref name="bytes"/>, or -1 for a large object.</summary>
        public static int For(ulong bytes)
        {
            if (bytes > MaxSmall)
                return -1;
            // Most objects are this small, and the first eight classes are 16 bytes apart.
            if (bytes <= 128)
                return bytes == 0 ? 0 : (int)((bytes - 1) / 16);
            var low = 0;
            var high = Count - 1;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (BlockBytes(middle) < bytes)
                    low = middle + 1;
                else
                    high = middle;
            }

            return low;
        }
    }
}
