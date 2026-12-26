namespace DotKernel.User.Runtime
{
    /// <summary>The partition the system was started from (#77), which the kernel tells Init alone.</summary>
    public static unsafe class BootVolume
    {
        /// <summary>
        /// Its GPT unique GUID as Storage writes one, <c>01234567-89AB-CDEF-0123-456789ABCDEF</c>; empty in any other program, and when the
        /// system was not started from a GPT disk.
        /// </summary>
        public static string Id
        {
            get
            {
                var info = Start.Info;
                if (info == null || (info->BootVolume.Low | info->BootVolume.High) == 0)
                    return string.Empty;
                var volume = info->BootVolume;
                var bytes = new byte[GuidText.Bytes];
                for (var i = 0; i < GuidText.Bytes; i++)
                    bytes[i] = (byte)((i < 8 ? volume.Low : volume.High) >> (i % 8 * 8));
                return GuidText.Of(bytes, 0);
            }
        }
    }
}
