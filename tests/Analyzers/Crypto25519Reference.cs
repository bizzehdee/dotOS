using System.Numerics;
using System.Security.Cryptography;

namespace DotKernel.Tests.Analyzers;

/// <summary>X25519 and Ed25519 once more, from the formulas of RFC 7748 and RFC 8032 with big integers: slow, plain, and unlike the library's (#93).</summary>
internal static class Crypto25519Reference
{
    public static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
    public static readonly BigInteger L = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493");
    private static readonly BigInteger s_d = Mod(-121665 * Inverse(121666));
    private static readonly (BigInteger X, BigInteger Y) s_base = (Root(Mod(4 * Inverse(5)), 0)!.Value, Mod(4 * Inverse(5)));

    public static byte[] X25519(byte[] scalar, byte[] u)
    {
        var k = Clamp(scalar);
        var masked = (byte[])u.Clone();
        masked[31] &= 0x7F;
        var x1 = Mod(Number(masked));
        BigInteger x2 = 1, z2 = 0, x3 = x1, z3 = 1;
        for (var t = 254; t >= 0; t--)
        {
            var bit = !((k >> t) & 1).IsZero;
            if (bit)
                (x2, z2, x3, z3) = (x3, z3, x2, z2);
            var (a, b, c, d) = (x2 + z2, x2 - z2, x3 + z3, x3 - z3);
            var (aa, bb, da, cb) = (a * a % P, b * b % P, d * a % P, c * b % P);
            x3 = Mod((da + cb) * (da + cb));
            z3 = Mod(x1 * Mod((da - cb) * (da - cb)));
            x2 = Mod(aa * bb);
            z2 = Mod((aa - bb) * (aa + (121665 * (aa - bb))));
            if (bit)
                (x2, z2, x3, z3) = (x3, z3, x2, z2);
        }

        return Bytes(Mod(x2 * Inverse(z2)));
    }

    public static (byte[] PublicKey, byte[] Signature) Sign(byte[] key, byte[] message)
    {
        var hash = SHA512.HashData(key);
        var a = Clamp(hash[..32]);
        var publicKey = Encode(Multiply(s_base, a));
        var r = Number(SHA512.HashData([.. hash[32..], .. message])) % L;
        var point = Encode(Multiply(s_base, r));
        var k = Number(SHA512.HashData([.. point, .. publicKey, .. message])) % L;
        return (publicKey, [.. point, .. Bytes((r + (k * a)) % L)]);
    }

    public static BigInteger Number(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true);

    public static byte[] Bytes(BigInteger value)
    {
        var bytes = new byte[32];
        value.TryWriteBytes(bytes, out _, isUnsigned: true);
        return bytes;
    }

    private static BigInteger Clamp(byte[] scalar)
    {
        var k = scalar[..32];
        k[0] &= 248;
        k[31] = (byte)((k[31] & 127) | 64);
        return Number(k);
    }

    private static BigInteger Mod(BigInteger value) => ((value % P) + P) % P;

    private static BigInteger Inverse(BigInteger value) => BigInteger.ModPow(Mod(value), P - 2, P);

    private static BigInteger? Root(BigInteger y, int sign)
    {
        var square = Mod(((y * y) - 1) * Inverse((s_d * y * y) + 1));
        var x = BigInteger.ModPow(square, (P + 3) / 8, P);
        if (Mod(x * x) != square)
            x = Mod(x * BigInteger.ModPow(2, (P - 1) / 4, P));
        if (Mod(x * x) != square)
            return null;
        return x.IsEven == (sign == 0) ? x : P - x;
    }

    private static (BigInteger X, BigInteger Y) Multiply((BigInteger X, BigInteger Y) point, BigInteger scalar)
    {
        (BigInteger X, BigInteger Y) sum = (0, 1);
        for (; !scalar.IsZero; scalar >>= 1)
        {
            if (!scalar.IsEven)
                sum = Add(sum, point);
            point = Add(point, point);
        }

        return sum;
    }

    private static (BigInteger X, BigInteger Y) Add((BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b)
    {
        var product = Mod(s_d * a.X * b.X * a.Y * b.Y);
        return (Mod(((a.X * b.Y) + (b.X * a.Y)) * Inverse(1 + product)), Mod(((a.Y * b.Y) + (a.X * b.X)) * Inverse(1 - product)));
    }

    private static byte[] Encode((BigInteger X, BigInteger Y) point)
    {
        var bytes = Bytes(point.Y);
        bytes[31] |= (byte)(point.X.IsEven ? 0 : 0x80);
        return bytes;
    }
}
