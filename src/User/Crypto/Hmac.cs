#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// HMAC (RFC 2104) with any hash. The time and the memory it touches depend on how long the key and the data are, and not on what they
    /// are. What was made of the key is cleared; a copy that the garbage collector left when it moved something is not.
    /// </summary>
    internal static class Hmac
    {
        private const byte InnerPad = 0x36;
        private const byte OuterPad = 0x5C;

        public static byte[] Hash(IHasher hasher, ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
        {
            var pad = new byte[hasher.BlockBytes];
            if (key.Length > pad.Length)
            {
                hasher.Append(key);
                var shorter = hasher.Finish();
                new ReadOnlySpan<byte>(shorter).CopyTo(pad);
                Array.Clear(shorter, 0, shorter.Length);
            }
            else
            {
                key.CopyTo(pad);
            }

            for (var i = 0; i < pad.Length; i++)
                pad[i] ^= InnerPad;
            hasher.Append(pad);
            hasher.Append(data);
            var inner = hasher.Finish();

            for (var i = 0; i < pad.Length; i++)
                pad[i] ^= InnerPad ^ OuterPad;
            hasher.Append(pad);
            hasher.Append(inner);
            Array.Clear(pad, 0, pad.Length);
            Array.Clear(inner, 0, inner.Length);
            return hasher.Finish();
        }
    }
}
