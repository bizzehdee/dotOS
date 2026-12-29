#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>Two sides make a secret that whoever listens does not know (RFC 7748, #93). Alone it does not show who the other side is.</summary>
    public static class X25519
    {
        public const int KeyBytes = 32;

        private const long A24 = 121665;

        /// <summary>The public key of a private one, which is any 32 random bytes; null for another length.</summary>
        public static byte[]? PublicKey(ReadOnlySpan<byte> privateKey)
        {
            if (privateKey.Length != KeyBytes)
                return null;
            var basePoint = new byte[KeyBytes];
            basePoint[0] = 9;
            return Multiply(privateKey, basePoint);
        }

        /// <summary>The secret that both have. Null when the other side sent a point with which it would be the same for everybody (RFC 7748 §6.1).</summary>
        public static byte[]? Agree(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> othersPublicKey)
        {
            if (privateKey.Length != KeyBytes || othersPublicKey.Length != KeyBytes)
                return null;
            var secret = Multiply(privateKey, othersPublicKey);
            return ConstantTime.AreEqual(secret, new byte[KeyBytes]) ? null : secret;
        }

        // The ladder of RFC 7748 §5, in its names.
        private static byte[] Multiply(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> u)
        {
            var k = new byte[KeyBytes];
            scalar.CopyTo(k);
            k[0] &= 0xF8;
            k[31] = (byte)((k[31] & 0x7F) | 0x40);
            var work = Field25519.NewWork();
            var x1 = Field25519.Read(u);
            var x2 = Field25519.New(1);
            var z2 = Field25519.New();
            var x3 = Field25519.Read(u);
            var z3 = Field25519.New(1);
            var a = Field25519.New();
            var b = Field25519.New();
            var c = Field25519.New();
            var d = Field25519.New();
            var e = Field25519.New();
            var a24 = Field25519.New();
            a24[0] = A24 & 0xFFFF;
            a24[1] = A24 >> 16;
            long swap = 0;
            for (var t = 254; t >= 0; t--)
            {
                long bit = (k[t / 8] >> (t % 8)) & 1;
                swap ^= bit;
                Field25519.Swap(x2, x3, swap);
                Field25519.Swap(z2, z3, swap);
                swap = bit;

                Field25519.Add(x2, z2, a);
                Field25519.Subtract(x2, z2, b);
                Field25519.Add(x3, z3, c);
                Field25519.Subtract(x3, z3, d);
                Field25519.Multiply(d, a, d, work);         // DA
                Field25519.Multiply(c, b, c, work);         // CB
                Field25519.Multiply(a, a, a, work);         // AA
                Field25519.Multiply(b, b, b, work);         // BB
                Field25519.Add(d, c, x3);
                Field25519.Multiply(x3, x3, x3, work);
                Field25519.Subtract(d, c, z3);
                Field25519.Multiply(z3, z3, z3, work);
                Field25519.Multiply(z3, x1, z3, work);
                Field25519.Multiply(a, b, x2, work);
                Field25519.Subtract(a, b, e);
                Field25519.Multiply(e, a24, z2, work);
                Field25519.Add(z2, a, z2);
                Field25519.Multiply(z2, e, z2, work);
            }

            Field25519.Swap(x2, x3, swap);
            Field25519.Swap(z2, z3, swap);
            Field25519.Invert(z2, z2, work);
            Field25519.Multiply(x2, z2, x2, work);
            var result = new byte[KeyBytes];
            Field25519.Write(x2, result);
            foreach (var each in new[] { x2, z2, x3, z3, a, b, c, d, e })
                Field25519.Clear(each);
            Array.Clear(work, 0, work.Length);
            Array.Clear(k, 0, k.Length);
            return result;
        }
    }
}
