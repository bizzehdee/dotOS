#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// The public key of RSA (RFC 8017, #93), to check signatures and nothing else: 2048 to 4096 bits, with SHA-256 or a longer hash. What it works on is public, so
    /// the time may show it.
    /// </summary>
    public sealed class RsaPublicKey
    {
        public const int MinBytes = 256;
        public const int MaxBytes = 512;

        private const uint LeastExponent = 65537;           // FIPS 186-5 §5.1; smaller ones made forgeries easy where a check was sloppy
        private const byte SaltMark = 1;
        private const byte Trailer = 0xBC;

        private readonly MontgomeryField _field;
        private readonly uint _exponent;

        private RsaPublicKey(uint[] modulus, int bits, uint exponent)
        {
            _field = new MontgomeryField(modulus);
            _exponent = exponent;
            Bits = bits;
        }

        public int Bits { get; }

        private int Bytes => (Bits + 7) / 8;

        /// <summary>Null when it is none that is accepted.</summary>
        /// <param name="modulus">Big-endian; zeros in front do not count.</param>
        /// <param name="exponent">The same.</param>
        public static RsaPublicKey? Create(ReadOnlySpan<byte> modulus, ReadOnlySpan<byte> exponent)
        {
            modulus = WithoutZeros(modulus);
            exponent = WithoutZeros(exponent);
            if (modulus.Length < MinBytes || modulus.Length > MaxBytes || (modulus[modulus.Length - 1] & 1) == 0 || exponent.Length is 0 or > 4)
                return null;
            var bits = modulus.Length * 8;
            for (var top = modulus[0]; (top & 0x80) == 0; top <<= 1)
                bits--;
            uint e = 0;
            foreach (var each in exponent)
                e = (e << 8) | each;
            if (bits < MinBytes * 8 || e < LeastExponent || (e & 1) == 0)
                return null;
            var padded = new byte[(modulus.Length + Limbs.LimbBytes - 1) / Limbs.LimbBytes * Limbs.LimbBytes];
            modulus.CopyTo(padded.AsSpan(padded.Length - modulus.Length));
            return new RsaPublicKey(Limbs.FromBigEndian(padded), bits, e);
        }

        /// <summary>RSASSA-PKCS1-v1_5 (§8.2.2). The whole expected block is made and compared, so there is nothing in it to misread.</summary>
        public bool VerifiesPkcs1(HashKind hash, ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature)
        {
            var hashBytes = Hashes.Bytes(hash);
            if (digest.Length != hashBytes || Open(signature) is not { } block)
                return false;
            // 0, 1, 255s, 0, then the DER of the hash's name and the hash.
            var expected = new byte[Bytes];
            expected.AsSpan().Fill(0xFF);
            expected[0] = 0;
            expected[1] = 1;
            var at = expected.Length - hashBytes;
            digest.CopyTo(expected.AsSpan(at));
            var name = new byte[]
            {
                0, 0x30, (byte)(17 + hashBytes), 0x30, 13, 6, 9, 0x60, 0x86, 0x48, 1, 0x65, 3, 4, 2, (byte)(hash == HashKind.Sha256 ? 1 : hash == HashKind.Sha384 ? 2 : 3), 5, 0,
                4, (byte)hashBytes,
            };
            name.AsSpan().CopyTo(expected.AsSpan(at - name.Length));
            return ConstantTime.AreEqual(block, expected);
        }

        /// <summary>RSASSA-PSS (§8.1.2), with the same hash for the mask and a salt as long as the hash, as TLS 1.3 has it.</summary>
        public bool VerifiesPss(HashKind hash, ReadOnlySpan<byte> digest, ReadOnlySpan<byte> signature)
        {
            var hashBytes = Hashes.Bytes(hash);
            if (digest.Length != hashBytes || Open(signature) is not { } block)
                return false;
            // The encoded message has a bit less than the modulus, so it can be a byte shorter.
            var bits = Bits - 1;
            ReadOnlySpan<byte> encoded = block;
            if (bits % 8 == 0)
            {
                if (block[0] != 0)
                    return false;
                encoded = encoded.Slice(1);
            }

            var unused = (8 * encoded.Length) - bits;
            var maskedLength = encoded.Length - hashBytes - 1;
            var h = encoded.Slice(maskedLength, hashBytes);
            if (encoded[encoded.Length - 1] != Trailer || encoded[0] >> (8 - unused) != 0)
                return false;
            var data = Mask(hash, h, maskedLength);
            for (var i = 0; i < maskedLength; i++)
                data[i] ^= encoded[i];
            data[0] &= (byte)(0xFF >> unused);
            var saltAt = maskedLength - hashBytes;
            for (var i = 0; i < saltAt - 1; i++)
            {
                if (data[i] != 0)
                    return false;
            }

            if (data[saltAt - 1] != SaltMark)
                return false;
            var hasher = Hashes.New(hash);
            hasher.Append(new byte[8]);
            hasher.Append(digest);
            hasher.Append(data.AsSpan(saltAt));
            return ConstantTime.AreEqual(hasher.Finish(), h);
        }

        // MGF1 (§B.2.1).
        private static byte[] Mask(HashKind hash, ReadOnlySpan<byte> seed, int length)
        {
            var mask = new byte[length];
            var hasher = Hashes.New(hash);
            var counter = new byte[4];
            for (var at = 0; at < length; counter[3]++)
            {
                hasher.Append(seed);
                hasher.Append(counter);
                var part = hasher.Finish();
                var taken = Math.Min(part.Length, length - at);
                part.AsSpan(0, taken).CopyTo(mask.AsSpan(at));
                at += taken;
            }

            return mask;
        }

        // The signature to the power of the exponent; null for one that is no number below the modulus.
        private byte[]? Open(ReadOnlySpan<byte> signature)
        {
            if (signature.Length != Bytes)
                return null;
            var padded = new byte[_field.Modulus.Length * Limbs.LimbBytes];
            signature.CopyTo(padded.AsSpan(padded.Length - signature.Length));
            var value = Limbs.FromBigEndian(padded);
            if (Limbs.Compare(value, _field.Modulus) >= 0)
                return null;
            Limbs.ToBigEndian(_field.FromMontgomery(_field.Power(_field.ToMontgomery(value), _exponent)), padded);
            return padded.AsSpan(padded.Length - signature.Length).ToArray();
        }

        private static ReadOnlySpan<byte> WithoutZeros(ReadOnlySpan<byte> number)
        {
            while (number.Length != 0 && number[0] == 0)
                number = number.Slice(1);
            return number;
        }
    }
}
