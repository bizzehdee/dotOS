#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>ECDSA verification on NIST P-256 (#93; FIPS 186-5, the curve from SP 800-186 section 3.2.1.3).</summary>
    public static class P256
    {
        public const int CoordinateBytes = 32;
        public const int SignatureBytes = 2 * CoordinateBytes;

        // The prime, the order, b, and the base point.
        internal static readonly PrimeCurve Curve = new PrimeCurve(
            "FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF",
            "FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551",
            "5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B",
            "6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296",
            "4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5");

        /// <summary>Whether (x, y), each 32 big-endian bytes, is a point of the curve other than infinity.</summary>
        public static bool IsOnCurve(ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) => Curve.IsOnCurve(x, y);

        /// <summary>
        /// Whether <paramref name="signature"/> (IEEE P1363: r then s, 32 big-endian bytes each) is a signature of
        /// <paramref name="digest"/> (a hash of any length) by the key (<paramref name="x"/>, <paramref name="y"/>).
        /// </summary>
        public static bool Verify(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature, ReadOnlySpan<byte> x, ReadOnlySpan<byte> y) =>
            Curve.Verify(digest, signature, x, y);
    }
}
