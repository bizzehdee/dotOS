#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// Signatures (RFC 8032 §5.1, #93). Signing does the same steps whatever the key is. Checking takes only the one way that §5.1.7 describes: S below the
    /// order, points in their only encoding, and the equation without the cofactor.
    /// </summary>
    public static class Ed25519
    {
        public const int KeyBytes = 32;
        public const int SignatureBytes = 64;

        // The order of the base point, 2^252 + 27742317777372353535851937790883648493, in little-endian bytes.
        private static readonly byte[] s_order = FromHex("edd3f55c1a631258d69cf7a2def9de1400000000000000000000000000000010");
        private static readonly long[] s_d = Field25519.Read(FromHex("a3785913ca4deb75abd841414d0a700098e879777940c78c73fe6f2bee6c0352"));
        private static readonly long[] s_rootOfMinusOne = Field25519.Read(FromHex("b0a00e4a271beec478e42fad0618432fa7d7fb3d99004d2b0bdfc14f8024832b"));
        private static readonly byte[] s_base = FromHex("5866666666666666666666666666666666666666666666666666666666666666");

        /// <summary>The public key of a private one, which is any 32 random bytes; null for another length.</summary>
        public static byte[]? PublicKey(ReadOnlySpan<byte> privateKey)
        {
            if (privateKey.Length != KeyBytes)
                return null;
            var secret = Expand(privateKey);
            var key = Encode(MultiplyBase(secret));
            Array.Clear(secret, 0, secret.Length);
            return key;
        }

        /// <param name="privateKey">32 bytes; for another length there is no signature.</param>
        public static byte[]? Sign(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> message)
        {
            if (privateKey.Length != KeyBytes)
                return null;
            var secret = Expand(privateKey);
            var publicKey = Encode(MultiplyBase(secret));
            var r = Reduce(Hash(secret.AsSpan(KeyBytes), default, message));
            var signature = new byte[SignatureBytes];
            Encode(MultiplyBase(r)).AsSpan().CopyTo(signature);
            var k = Reduce(Hash(signature.AsSpan(0, KeyBytes), publicKey, message));

            // S = r + k·s mod L
            var sum = new long[2 * KeyBytes];
            for (var i = 0; i < KeyBytes; i++)
                sum[i] = r[i];
            for (var i = 0; i < KeyBytes; i++)
            {
                for (var j = 0; j < KeyBytes; j++)
                    sum[i + j] += k[i] * (long)secret[j];
            }

            Reduce(sum).AsSpan().CopyTo(signature.AsSpan(KeyBytes));
            Array.Clear(secret, 0, secret.Length);
            Array.Clear(r, 0, r.Length);
            return signature;
        }

        public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
        {
            if (publicKey.Length != KeyBytes || signature.Length != SignatureBytes || !IsBelowOrder(signature.Slice(KeyBytes)) || !TryDecode(publicKey, out var minusA))
                return false;
            // R = S·B - k·A. R is compared as bytes, so another encoding of it is refused.
            Negate(minusA!);
            var k = Reduce(Hash(signature.Slice(0, KeyBytes), publicKey, message));
            var sum = MultiplyBase(signature.Slice(KeyBytes));
            Add(sum, Multiply(minusA!, k), new Workspace());
            return ConstantTime.AreEqual(Encode(sum), signature.Slice(0, KeyBytes));
        }

        // The scalar, and what makes the nonce.
        private static byte[] Expand(ReadOnlySpan<byte> privateKey)
        {
            var secret = Sha512.Hash(privateKey);
            secret[0] &= 0xF8;
            secret[31] = (byte)((secret[31] & 0x7F) | 0x40);
            return secret;
        }

        private static long[] Hash(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, ReadOnlySpan<byte> message)
        {
            var hasher = new Sha512Hasher();
            hasher.Append(first);
            hasher.Append(second);
            hasher.Append(message);
            var hash = hasher.Finish();
            var digits = new long[hash.Length];
            for (var i = 0; i < digits.Length; i++)
                digits[i] = hash[i];
            Array.Clear(hash, 0, hash.Length);
            return digits;
        }

        // Modulo the order, from the highest of 64 digits of 8 bits down: 2^252 is minus the small part of the order. The digits may have a sign.
        private static byte[] Reduce(long[] x)
        {
            long carry;
            for (var i = 63; i >= 32; i--)
            {
                carry = 0;
                int j;
                for (j = i - 32; j < i - 12; j++)
                {
                    x[j] += carry - (16 * x[i] * s_order[j - (i - 32)]);
                    carry = (x[j] + 128) >> 8;
                    x[j] -= carry << 8;
                }

                x[j] += carry;
                x[i] = 0;
            }

            carry = 0;
            for (var j = 0; j < 32; j++)
            {
                x[j] += carry - ((x[31] >> 4) * s_order[j]);
                carry = x[j] >> 8;
                x[j] &= 255;
            }

            for (var j = 0; j < 32; j++)
                x[j] -= carry * s_order[j];
            var reduced = new byte[KeyBytes];
            for (var i = 0; i < 32; i++)
            {
                x[i + 1] += x[i] >> 8;
                reduced[i] = (byte)x[i];
            }

            Array.Clear(x, 0, x.Length);
            return reduced;
        }

        private static bool IsBelowOrder(ReadOnlySpan<byte> scalar)
        {
            for (var i = KeyBytes - 1; i >= 0; i--)
            {
                if (scalar[i] != s_order[i])
                    return scalar[i] < s_order[i];
            }

            return false;
        }

        private static Point MultiplyBase(ReadOnlySpan<byte> scalar)
        {
            TryDecode(s_base, out var point);
            return Multiply(point!, scalar);
        }

        // One doubling and one addition for each bit, whatever it is.
        // The point is used up; what is left in it and in the workspace would tell of the scalar.
        private static Point Multiply(Point point, ReadOnlySpan<byte> scalar)
        {
            var work = new Workspace();
            var result = new Point();
            result.Y[0] = result.Z[0] = 1;
            for (var i = 255; i >= 0; i--)
            {
                long bit = (scalar[i / 8] >> (i % 8)) & 1;
                Swap(result, point, bit);
                Add(point, result, work);
                Add(result, result, work);
                Swap(result, point, bit);
            }

            work.Clear();
            point.Clear();
            return result;
        }

        private static void Swap(Point a, Point b, long bit)
        {
            Field25519.Swap(a.X, b.X, bit);
            Field25519.Swap(a.Y, b.Y, bit);
            Field25519.Swap(a.Z, b.Z, bit);
            Field25519.Swap(a.T, b.T, bit);
        }

        // p += q, which may be the same: §5.1.4's formula has no exceptions on this curve.
        private static void Add(Point p, Point q, Workspace w)
        {
            Field25519.Subtract(p.Y, p.X, w.A);
            Field25519.Subtract(q.Y, q.X, w.T);
            Field25519.Multiply(w.A, w.T, w.A, w.Product);
            Field25519.Add(p.Y, p.X, w.B);
            Field25519.Add(q.Y, q.X, w.T);
            Field25519.Multiply(w.B, w.T, w.B, w.Product);
            Field25519.Multiply(p.T, q.T, w.C, w.Product);
            Field25519.Multiply(w.C, w.TwiceD, w.C, w.Product);
            Field25519.Multiply(p.Z, q.Z, w.D, w.Product);
            Field25519.Add(w.D, w.D, w.D);
            Field25519.Subtract(w.B, w.A, w.E);
            Field25519.Subtract(w.D, w.C, w.F);
            Field25519.Add(w.D, w.C, w.G);
            Field25519.Add(w.B, w.A, w.H);
            Field25519.Multiply(w.E, w.F, p.X, w.Product);
            Field25519.Multiply(w.G, w.H, p.Y, w.Product);
            Field25519.Multiply(w.F, w.G, p.Z, w.Product);
            Field25519.Multiply(w.E, w.H, p.T, w.Product);
        }

        private static void Negate(Point point)
        {
            var zero = Field25519.New();
            Field25519.Subtract(zero, point.X, point.X);
            Field25519.Subtract(zero, point.T, point.T);
        }

        // The point is used up: its Z would tell of the scalar that made it.
        private static byte[] Encode(Point point)
        {
            var work = Field25519.NewWork();
            var inverse = Field25519.New();
            var x = Field25519.New();
            var y = Field25519.New();
            Field25519.Invert(point.Z, inverse, work);
            Field25519.Multiply(point.X, inverse, x, work);
            Field25519.Multiply(point.Y, inverse, y, work);
            var bytes = new byte[KeyBytes];
            var xBytes = new byte[KeyBytes];
            Field25519.Write(x, xBytes);
            Field25519.Write(y, bytes);
            bytes[31] |= (byte)((xBytes[0] & 1) << 7);
            point.Clear();
            Field25519.Clear(inverse);
            Array.Clear(work, 0, work.Length);
            return bytes;
        }

        // §5.1.3. Only public points are decoded, so it may stop early.
        private static bool TryDecode(ReadOnlySpan<byte> bytes, out Point? point)
        {
            point = null;
            var work = Field25519.NewWork();
            var y = Field25519.Read(bytes);
            var again = new byte[KeyBytes];
            Field25519.Write(y, again);
            var sign = bytes[31] >> 7;
            again[31] |= (byte)(sign << 7);
            if (!ConstantTime.AreEqual(again, bytes))
                return false;                               // y is not below the prime

            // x² = (y² - 1) / (dy² + 1), and x = uv³(uv⁷)^((p-5)/8), or that times the root of -1.
            var one = Field25519.New(1);
            var u = Field25519.New();
            var v = Field25519.New();
            Field25519.Multiply(y, y, u, work);
            Field25519.Multiply(u, s_d, v, work);
            Field25519.Subtract(u, one, u);
            Field25519.Add(v, one, v);
            var v3 = Field25519.New();
            var x = Field25519.New();
            var t = Field25519.New();
            Field25519.Multiply(v, v, v3, work);
            Field25519.Multiply(v3, v, v3, work);
            Field25519.Multiply(v3, v3, t, work);
            Field25519.Multiply(t, v, t, work);
            Field25519.Multiply(t, u, t, work);
            Field25519.PowerForRoot(t, t, work);
            Field25519.Multiply(t, v3, x, work);
            Field25519.Multiply(x, u, x, work);
            if (!IsRoot(x, u, v, work))
            {
                Field25519.Multiply(x, s_rootOfMinusOne, x, work);
                if (!IsRoot(x, u, v, work))
                    return false;
            }

            Field25519.Write(x, again);
            if (sign == 1 && ConstantTime.AreEqual(again, new byte[KeyBytes]))
                return false;
            if ((again[0] & 1) != sign)
                Field25519.Subtract(Field25519.New(), x, x);
            point = new Point(x, y, one);
            Field25519.Multiply(x, y, point.T, work);
            return true;
        }

        // Whether v·x² is u.
        private static bool IsRoot(long[] x, long[] u, long[] v, long[] work)
        {
            var t = Field25519.New();
            Field25519.Multiply(x, x, t, work);
            Field25519.Multiply(t, v, t, work);
            var left = new byte[KeyBytes];
            var right = new byte[KeyBytes];
            Field25519.Write(t, left);
            Field25519.Write(u, right);
            return ConstantTime.AreEqual(left, right);
        }

        private static byte[] FromHex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = (byte)(Nibble(text[2 * i]) << 4 | Nibble(text[(2 * i) + 1]));
            return bytes;
        }

        private static int Nibble(char c) => c <= '9' ? c - '0' : c - 'a' + 10;

        /// <summary>x = X/Z, y = Y/Z, xy = T/Z.</summary>
        private sealed class Point
        {
            public Point() : this(Field25519.New(), Field25519.New(), Field25519.New())
            {
            }

            public Point(long[] x, long[] y, long[] z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public long[] X { get; }

            public long[] Y { get; }

            public long[] Z { get; }

            public long[] T { get; } = Field25519.New();

            public void Clear()
            {
                foreach (var each in new[] { X, Y, Z, T })
                    Field25519.Clear(each);
            }
        }

        /// <summary>The names of §5.1.4, so that nothing is allocated for each step.</summary>
        private sealed class Workspace
        {
            public Workspace() => Field25519.Add(s_d, s_d, TwiceD);

            public long[] TwiceD { get; } = Field25519.New();

            public long[] A { get; } = Field25519.New();

            public long[] B { get; } = Field25519.New();

            public long[] C { get; } = Field25519.New();

            public long[] D { get; } = Field25519.New();

            public long[] E { get; } = Field25519.New();

            public long[] F { get; } = Field25519.New();

            public long[] G { get; } = Field25519.New();

            public long[] H { get; } = Field25519.New();

            public long[] T { get; } = Field25519.New();

            public long[] Product { get; } = Field25519.NewWork();

            public void Clear()
            {
                foreach (var each in new[] { A, B, C, D, E, F, G, H, T })
                    Field25519.Clear(each);
                Array.Clear(Product, 0, Product.Length);
            }
        }
    }
}
