#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// ECDSA verification on a curve y² = x³ - 3x + b over a prime field (#51, #93; FIPS 186-5 section 6.4.2): <see cref="P256"/> and
    /// <see cref="P384"/>. Points are Jacobian (X, Y, Z) with x = X/Z², y = Y/Z³, coordinates in Montgomery form; Z = 0
    /// is the point at infinity. The curve's a is -3, which the doubling uses (Bernstein and Lange, dbl-2001-b; addition
    /// add-2007-bl). Verification handles only public values, so nothing here needs to run in constant time.
    /// </summary>
    internal sealed class PrimeCurve
    {
        public PrimeCurve(string prime, string order, string b, string gx, string gy)
        {
            CoordinateBytes = prime.Length / 2;
            Prime = Hex(prime);
            Order = Hex(order);
            B = Hex(b);
            Gx = Hex(gx);
            Gy = Hex(gy);
            Field = new MontgomeryField(Prime);
            Scalars = new MontgomeryField(Order);
        }

        public int CoordinateBytes { get; }

        public uint[] Prime { get; }

        public uint[] Order { get; }

        public uint[] B { get; }

        public uint[] Gx { get; }

        public uint[] Gy { get; }

        private MontgomeryField Field { get; }

        private MontgomeryField Scalars { get; }

        /// <summary>Whether (x, y), each big-endian in <see cref="CoordinateBytes"/>, is a point of the curve other than infinity.</summary>
        public bool IsOnCurve(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) =>
            x.Length == CoordinateBytes && y.Length == CoordinateBytes && IsOnCurve(Limbs.FromBigEndian(x), Limbs.FromBigEndian(y));

        /// <summary>
        /// Whether <paramref name="signature"/> (IEEE P1363: r then s, big-endian) is a signature of <paramref name="digest"/>, a hash of any length, by the
        /// key (<paramref name="x"/>, <paramref name="y"/>).
        /// </summary>
        public bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> x, ReadOnlySpan<byte> y)
        {
            if (digest.Length == 0 || signature.Length != 2 * CoordinateBytes || !IsOnCurve(x, y))
                return false;
            var r = Limbs.FromBigEndian(signature.Slice(0, CoordinateBytes));
            var s = Limbs.FromBigEndian(signature.Slice(CoordinateBytes));
            if (Limbs.IsZero(r) || Limbs.IsZero(s) || Limbs.Compare(r, Order) >= 0 || Limbs.Compare(s, Order) >= 0)
                return false;

            // e is the start of the digest as an integer with as many bits as the order, reduced mod n: it is below 2n, one subtraction.
            var start = new byte[CoordinateBytes];
            if (digest.Length >= CoordinateBytes)
                digest.Slice(0, CoordinateBytes).CopyTo(start);
            else
                digest.CopyTo(start.AsSpan(CoordinateBytes - digest.Length));
            var e = Limbs.FromBigEndian(start);
            if (Limbs.Compare(e, Order) >= 0)
                Limbs.Subtract(e, Order, e);

            var w = Scalars.Invert(Scalars.ToMontgomery(s));
            var u1 = Scalars.FromMontgomery(Scalars.Multiply(Scalars.ToMontgomery(e), w));
            var u2 = Scalars.FromMontgomery(Scalars.Multiply(Scalars.ToMontgomery(r), w));

            var sum = TwoScalars(u1, Affine(Gx, Gy), u2, Affine(Limbs.FromBigEndian(x), Limbs.FromBigEndian(y)));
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
        private bool IsOnCurve(uint[] x, uint[] y)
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
        private Point TwoScalars(uint[] u1, Point g, uint[] u2, Point q)
        {
            var both = Add(g, q);
            var result = Infinity();
            for (var bit = (32 * Order.Length) - 1; bit >= 0; bit--)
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

        private Point Affine(uint[] x, uint[] y)
        {
            var one = new uint[Prime.Length];
            one[0] = 1;
            return new Point(Field.ToMontgomery(x), Field.ToMontgomery(y), Field.ToMontgomery(one));
        }

        // dbl-2001-b, for a = -3.
        private Point Double(Point p)
        {
            if (p.IsInfinity || Limbs.IsZero(p.Y))
                return Infinity();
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
        private Point Add(Point p, Point q)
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
                return Limbs.IsZero(sDifference) ? Double(p) : Infinity();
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

        private Point Infinity() => new Point(new uint[Prime.Length], new uint[Prime.Length], new uint[Prime.Length]);

        private static uint[] Hex(string text)
        {
            var bytes = new byte[text.Length / 2];
            for (var i = 0; i < bytes.Length; i++)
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
        }
    }
}
