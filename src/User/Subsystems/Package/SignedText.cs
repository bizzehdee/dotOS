#nullable enable
using System;
using DotKernel.Crypto;

namespace DotKernel.PackageSubsystem
{
    /// <summary>
    /// The form that a package's header (#78) and a repository's index (#92) share: lines of printable ASCII, of which the first three are the format, the algorithm and
    /// the key's fingerprint, and the last is the signature over every byte before it. Apart from those three nothing is looked at until the signature holds. The first
    /// line keeps the one from standing for the other. Pure: tested on the host.
    /// </summary>
    internal static class SignedText
    {
        /// <summary>The first line that is the text's own.</summary>
        public const int FirstLine = 3;

        private const string AlgorithmLine = "algorithm ecdsa-p384-sha384";
        private const string SignatureStart = "signature ";

        /// <summary>All lines but the signature's, when <paramref name="key"/> signed them; otherwise null, and why.</summary>
        public static string[]? Read(ReadOnlySpan<byte> text, string format, P384PublicKey key, out string problem)
        {
            var signed = SignedBytes(text);
            if (signed == 0)
                return Refuse("it has no signature", out problem);
            var signature = Encodings.FromBase64(Readable(text.Slice(signed + SignatureStart.Length, text.Length - 1 - signed - SignatureStart.Length)));
            if (signature == null || signature.Length != P384.SignatureBytes)
                return Refuse("its signature is not 96 bytes of Base64", out problem);
            var start = format + "\n" + AlgorithmLine + "\n";
            if (!StartsWith(text, start))
                return Refuse("its format or algorithm is not one that this system knows", out problem);
            if (!StartsWith(text.Slice(start.Length), "key " + key.Fingerprint + "\n"))
                return Refuse("it is signed with another key", out problem);
            if (!key.Verifies(text.Slice(0, signed), signature))
                return Refuse("its signature does not verify", out problem);
            problem = string.Empty;
            return Readable(text.Slice(0, signed - 1)).Split('\n');
        }

        public static bool TryValue(string line, string start, out string value)
        {
            var isThere = line.StartsWith(start) && line.Length > start.Length;
            value = isThere ? line.Substring(start.Length) : string.Empty;
            return isThere;
        }

        /// <summary>A SHA-384 in small hexadecimal digits.</summary>
        public static bool IsHash(string text)
        {
            if (text.Length != 2 * Sha384.HashBytes)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (!((text[i] >= '0' && text[i] <= '9') || (text[i] >= 'a' && text[i] <= 'f')))
                    return false;
            }

            return true;
        }

        private static string[]? Refuse(string why, out string problem)
        {
            problem = why;
            return null;
        }

        // How much is before the signature's line, which is the last and has its end; 0 when there is no such line.
        private static int SignedBytes(ReadOnlySpan<byte> text)
        {
            if (text.Length == 0 || text[text.Length - 1] != '\n')
                return 0;
            var start = text.Length - 1;
            while (start > 0 && text[start - 1] != '\n')
                start--;
            return StartsWith(text.Slice(start), SignatureStart) ? start : 0;
        }

        private static bool StartsWith(ReadOnlySpan<byte> text, string start)
        {
            if (text.Length < start.Length)
                return false;
            for (var i = 0; i < start.Length; i++)
            {
                if (text[i] != start[i])
                    return false;
            }

            return true;
        }

        // What is not printable ASCII becomes something that no field may have.
        private static string Readable(ReadOnlySpan<byte> bytes)
        {
            var chars = new char[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
                chars[i] = bytes[i] == '\n' || (bytes[i] >= 0x20 && bytes[i] < 0x7F) ? (char)bytes[i] : '?';
            return new string(chars);
        }
    }
}
