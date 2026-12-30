#nullable disable

using DotKernel.Core.Boot;

namespace DotOS.Processes
{
    /// <summary>Makes a ustar archive with some of another's members (#222). Pure: compiled into the runtime and into tests/Host.</summary>
    internal static unsafe class ArchiveSelection
    {
        private const ulong EndBytes = 2 * TarArchive.BlockBytes;       // what marks the end: zeros

        /// <summary>
        /// Copies the members whose names start with <paramref name="prefix"/>, and the one called <paramref name="name"/>, with their headers and in their order. Returns how many
        /// bytes the new archive has.
        /// </summary>
        /// <param name="target">All zeros, and with room for that many; null to learn the size first.</param>
        public static ulong Copy(byte* archive, ulong length, string prefix, string name, byte* target)
        {
            ulong offset = 0;
            ulong copied = 0;
            while (TarArchive.TryNext(archive, length, ref offset, out var member, out var data, out _))
            {
                if (!member.StartsWith(prefix, System.StringComparison.Ordinal) && member != name)
                    continue;
                // TryNext went past its last block; its header is the block before its data.
                var from = data - TarArchive.BlockBytes;
                var bytes = (ulong)(archive + offset - from);
                if (target != null)
                {
                    for (ulong i = 0; i < bytes; i++)
                        target[copied + i] = from[i];
                }

                copied += bytes;
            }

            return copied + EndBytes;
        }
    }
}
