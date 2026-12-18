using DotKernel.Core.Boot;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// The per-process key for string hashing (#44): two SipHash-2-4 outputs keyed by the 16 random bytes the kernel gives
    /// every process (<c>StartInfo.Random</c>), one per domain byte. SipHash is a PRF, so the key reveals nothing of the
    /// stack cookie or the heap's place, which use those bytes directly. Pure: compiled into the user runtime and into
    /// tests/Host.
    /// </summary>
    internal static class HashKeys
    {
        private const byte StringHashFirst = 0x53;
        private const byte StringHashSecond = 0x54;

        public static void Derive(ulong random0, ulong random1, out ulong key0, out ulong key1)
        {
            key0 = Output(random0, random1, StringHashFirst);
            key1 = Output(random0, random1, StringHashSecond);
        }

        private static ulong Output(ulong random0, ulong random1, byte domain)
        {
            var hash = new SipHash24(random0, random1);
            hash.AppendByte(domain);
            return hash.Finish();
        }
    }
}
