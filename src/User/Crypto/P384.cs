#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>ECDSA verification on NIST P-384 (#51; FIPS 186-5, the curve from SP 800-186 section 3.2.1.4).</summary>
    public static class P384
    {
        public const int CoordinateBytes = 48;
        public const int SignatureBytes = 2 * CoordinateBytes;

        // The prime, the order, b, and the base point.
        internal static readonly PrimeCurve Curve = new PrimeCurve(
            "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFFFF0000000000000000FFFFFFFF",
            "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973",
            "B3312FA7E23EE7E4988E056BE3F82D19181D9C6EFE8141120314088F5013875AC656398D8A2ED19D2A85C8EDD3EC2AEF",
            "AA87CA22BE8B05378EB1C71EF320AD746E1D3B628BA79B9859F741E082542A385502F25DBF55296C3A545E3872760AB7",
            "3617DE4A96262C6F5D9E98BF9292DC29F8F41DBD289A147CE9DA3113B5F0B8C00A60B1CE1D7E819D7A431D7C90EA0E5F");

        /// <summary>Whether (x, y), each 48 big-endian bytes, is a point of the curve other than infinity.</summary>
        public static bool IsOnCurve(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) => Curve.IsOnCurve(x, y);

        /// <summary>
        /// Whether <paramref name="signature"/> (IEEE P1363: r then s, 48 big-endian bytes each) is a signature of
        /// <paramref name="digest"/> (a hash of any length) by the key (<paramref name="x"/>, <paramref name="y"/>).
        /// </summary>
        public static bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) =>
            Curve.Verify(digest, signature, x, y);
    }
}
