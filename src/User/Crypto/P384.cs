#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// ECDSA verification on NIST P-384 (#51; FIPS 186-5 section 6.4.2, curve from SP 800-186 section 3.2.1.4), with
    /// SHA-384 as the hash. Points are Jacobian (X, Y, Z) with x = X/Z², y = Y/Z³, coordinates in Montgomery form; Z = 0
    /// is the point at infinity. The curve's a is -3, which the doubling uses (Bernstein and Lange, dbl-2001-b; addition
    /// add-2007-bl). Verification handles only public values, so nothing here needs to run in constant time.
    /// </summary>
    public static class P384
    {
        public const int CoordinateBytes = 48;
        public const int SignatureBytes = 96;

        // SP 800-186: p = 2^384 - 2^128 - 2^96 + 2^32 - 1, the order n, b, and the base point G.
        internal static readonly uint[] Prime = Hex("FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFFFF0000000000000000FFFFFFFF");
        internal static readonly uint[] Order = Hex("FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973");
        internal static readonly uint[] B = Hex("B3312FA7E23EE7E4988E056BE3F82D19181D9C6EFE8141120314088F5013875AC656398D8A2ED19D2A85C8EDD3EC2AEF");
        internal static readonly uint[] Gx = Hex("AA87CA22BE8B05378EB1C71EF320AD746E1D3B628BA79B9859F741E082542A385502F25DBF55296C3A545E3872760AB7");
        internal static readonly uint[] Gy = Hex("3617DE4A96262C6F5D9E98BF9292DC29F8F41DBD289A147CE9DA3113B5F0B8C00A60B1CE1D7E819D7A431D7C90EA0E5F");

        private static readonly MontgomeryField Field = new MontgomeryField(Prime);
        private static readonly MontgomeryField Scalars = new MontgomeryField(Order);

        /// <summary>Whether (x, y), each 48 big-endian bytes, is a point of the curve other than infinity.</summary>
        public static bool IsOnCurve(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) => IsOnCurve(Limbs.FromBigEndian(x), Limbs.FromBigEndian(y));

        /// <summary>
        /// Whether <paramref name="signature"/> (IEEE P1363: r then s, 48 big-endian bytes each) is a signature of
        /// <paramref name="digest"/> (a SHA-384 hash) by the key (<paramref name="x"/>, <paramref name="y"/>).
        /// </summary>
        public static bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> x, ReadOnlySpan<byte> y)
        {
            if (digest.Length != Sha384.HashBytes || signature.Length != SignatureBytes || x.Length != CoordinateBytes || y.Length != CoordinateBytes)
                return false;
            var qx = Limbs.FromBigEndian(x);
            var qy = Limbs.FromBigEndian(y);
            if (!IsOnCurve(qx, qy))
                return false;
            var r = Limbs.FromBigEndian(signature.Slice(0, CoordinateBytes));
            var s = Limbs.FromBigEndian(signature.Slice(CoordinateBytes));
            if (Limbs.IsZero(r) || Limbs.IsZero(s) || Limbs.Compare(r, Order) >= 0 || Limbs.Compare(s, Order) >= 0)
                return false;

            // e is the digest as an integer (384 bits, so nothing to cut), reduced mod n: 2^384 < 2n, one subtraction.
            var e = Limbs.FromBigEndian(digest);
            if (Limbs.Compare(e, Order) >= 0)
                Limbs.Subtract(e, Order, e);

            var w = Scalars.Invert(Scalars.ToMontgomery(s));
            var u1 = Scalars.FromMontgomery(Scalars.Multiply(Scalars.ToMontgomery(e), w));
            var u2 = Scalars.FromMontgomery(Scalars.Multiply(Scalars.ToMontgomery(r), w));

            var g = Affine(Gx, Gy);
            var q = Affine(qx, qy);
            var sum = TwoScalars(u1, g, u2, q);
            if (sum.IsInfinity)
                return false;

            // v = x mod n; x < p < 2n, so at most one subtraction.
            var zInverse = Field.Invert(sum.Z);
            var xValue = Field.FromMontgomery(Field.Multiply(sum.X, Field.Square(zInverse)));
            if (Limbs.Compare(xValue, Order) >= 0)
                Limbs.Subtract(xValue, Order, xValue);
            return Limbs.Compare(xValue, r) == 0;
        }

        // y² = x³ - 3x + b mod p, with x and y below p.
        private static bool IsOnCurve(uint[] x, uint[] y)
        {
            if (Limbs.Compare(x, Prime) >= 0 || Limbs.Compare(y, Prime) >= 0)
                return false;
            var mx = Field.ToMontgomery(x);
            var my = Field.ToMontgomery(y);
            var left = Field.Square(my);
            var x3 = Field.Multiply(Field.Square(mx), mx);
            var threeX = Field.Add(Field.Add(mx, mx), mx);
            var right = Field.Add(Field.Subtract(x3, threeX), Field.ToMontgomery(B));
            return Limbs.Compare(left, right) == 0;
        }

        // u1·G + u2·Q by Shamir's trick: one doubling a bit, adding G, Q or G+Q as the bits say.
        private static Point TwoScalars(uint[] u1, Point g, uint[] u2, Point q)
        {
            var both = Add(g, q);
            var result = Point.Infinity();
            for (var bit = 32 * Limbs.Count - 1; bit >= 0; bit--)
            {
                result = Double(result);
                var first = Limbs.Bit(u1, bit);
                var second = Limbs.Bit(u2, bit);
                if (first && second)
                    result = Add(result, both);
                else if (first)
                    result = Add(result, g);
                else if (second)
                    result = Add(result, q);
            }

            return result;
        }

        private static Point Affine(uint[] x, uint[] y)
        {
            var one = Limbs.New();
            one[0] = 1;
            return new Point(Field.ToMontgomery(x), Field.ToMontgomery(y), Field.ToMontgomery(one));
        }

        // dbl-2001-b, for a = -3.
        private static Point Double(Point p)
        {
            if (p.IsInfinity || Limbs.IsZero(p.Y))
                return Point.Infinity();
            var delta = Field.Square(p.Z);
            var gamma = Field.Square(p.Y);
            var beta = Field.Multiply(p.X, gamma);
            var t = Field.Multiply(Field.Subtract(p.X, delta), Field.Add(p.X, delta));
            var alpha = Field.Add(Field.Add(t, t), t);
            var fourBeta = Field.Add(Field.Add(beta, beta), Field.Add(beta, beta));
            var eightBeta = Field.Add(fourBeta, fourBeta);
            var x3 = Field.Subtract(Field.Square(alpha), eightBeta);
            var yz = Field.Add(p.Y, p.Z);
            var z3 = Field.Subtract(Field.Subtract(Field.Square(yz), gamma), delta);
            var gamma2 = Field.Square(gamma);
            var eightGamma2 = Field.Add(Field.Add(Field.Add(gamma2, gamma2), Field.Add(gamma2, gamma2)), Field.Add(Field.Add(gamma2, gamma2), Field.Add(gamma2, gamma2)));
            var y3 = Field.Subtract(Field.Multiply(alpha, Field.Subtract(fourBeta, x3)), eightGamma2);
            return new Point(x3, y3, z3);
        }

        // add-2007-bl, with the cases it leaves out: either side infinity, P + P and P + (-P).
        private static Point Add(Point p, Point q)
        {
            if (p.IsInfinity)
                return q;
            if (q.IsInfinity)
                return p;
            var z1z1 = Field.Square(p.Z);
            var z2z2 = Field.Square(q.Z);
            var u1 = Field.Multiply(p.X, z2z2);
            var u2 = Field.Multiply(q.X, z1z1);
            var s1 = Field.Multiply(Field.Multiply(p.Y, q.Z), z2z2);
            var s2 = Field.Multiply(Field.Multiply(q.Y, p.Z), z1z1);
            var h = Field.Subtract(u2, u1);
            var sDifference = Field.Subtract(s2, s1);
            if (Limbs.IsZero(h))
                return Limbs.IsZero(sDifference) ? Double(p) : Point.Infinity();
            var r = Field.Add(sDifference, sDifference);
            var twoH = Field.Add(h, h);
            var i = Field.Square(twoH);
            var j = Field.Multiply(h, i);
            var v = Field.Multiply(u1, i);
            var x3 = Field.Subtract(Field.Subtract(Field.Square(r), j), Field.Add(v, v));
            var s1j = Field.Multiply(s1, j);
            var y3 = Field.Subtract(Field.Multiply(r, Field.Subtract(v, x3)), Field.Add(s1j, s1j));
            var zSum = Field.Add(p.Z, q.Z);
            var z3 = Field.Multiply(Field.Subtract(Field.Subtract(Field.Square(zSum), z1z1), z2z2), h);
            return new Point(x3, y3, z3);
        }

        private static uint[] Hex(string text)
        {
            var bytes = new byte[Limbs.Bytes];
            for (var i = 0; i < Limbs.Bytes; i++)
                bytes[i] = (byte)(Nibble(text[2 * i]) << 4 | Nibble(text[2 * i + 1]));
            return Limbs.FromBigEndian(bytes);
        }

        private static int Nibble(char c) => c <= '9' ? c - '0' : c - 'A' + 10;

        private readonly struct Point
        {
            public Point(uint[] x, uint[] y, uint[] z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            public uint[] X { get; }

            public uint[] Y { get; }

            public uint[] Z { get; }

            public bool IsInfinity => Limbs.IsZero(Z);

            public static Point Infinity() => new Point(Limbs.New(), Limbs.New(), Limbs.New());
        }
    }
}
