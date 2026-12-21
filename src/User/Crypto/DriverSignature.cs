#nullable enable

using System;

namespace DotKernel.Crypto
{
    /// <summary>
    /// A driver package's signature record (#45, #50, #51), checked as <c>dk-sign</c> (tools/Sign/Signer.cs) checks it: the
    /// format and algorithm, the trusted key's fingerprint, the ELF's and the manifest's SHA-384, and the P1363 signature
    /// over the UTF-8 bytes of every line before it, each line ending in a newline.
    /// </summary>
    public static class DriverSignature
    {
        private const string FormatLine = "dotkernel-signature 1";
        private const string AlgorithmLine = "algorithm ecdsa-p384-sha384";
        private const int MaxLines = 16;

        /// <summary>
        /// As <see cref="Failure(ReadOnlySpan{byte}, ReadOnlySpan{byte}, ReadOnlySpan{byte}, P384PublicKey)"/>, and the record must
        /// name <paramref name="name"/> of kind <paramref name="kind"/> (#59: an app's record, so one signed program's record
        /// cannot be put beside another).
        /// </summary>
        public static string? Failure(ReadOnlySpan<byte> elf, ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> record, P384PublicKey key, string name, string kind)
        {
            var failure = Failure(elf, manifest, record, key);
            if (failure != null)
                return failure;
            var lines = Lines(record);
            if (lines![3] != "name " + name)
                return "the record names another program";
            return lines[4] != "kind " + kind ? "the record is for another kind of program" : null;
        }

        /// <summary>Null when <paramref name="record"/> is a valid signature of the package by <paramref name="key"/>; otherwise why not.</summary>
        public static string? Failure(ReadOnlySpan<byte> elf, ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> record, P384PublicKey key)
        {
            var lines = Lines(record);
            if (lines == null || lines.Length < 8)
                return "the record is not a signature record";
            if (lines[0] != FormatLine || lines[1] != AlgorithmLine)
                return "the record's format or algorithm is not one this verifier knows";
            if (lines[2] != "key " + key.Fingerprint)
                return "signed with another key";
            if (!lines[3].StartsWith("name ") || !lines[4].StartsWith("kind "))
                return "the record names no program or kind";
            if (lines[5] != "sha384 " + Encodings.ToHex(Sha384.Hash(elf)))
                return "the ELF does not match the record";
            if (lines[6] != "manifest-sha384 " + Encodings.ToHex(Sha384.Hash(manifest)))
                return "the manifest does not match the record";
            if (!lines[7].StartsWith("signature "))
                return "the record has no signature line";

            var signature = Encodings.FromBase64(lines[7].Substring("signature ".Length));
            if (signature == null || signature.Length != P384.SignatureBytes)
                return "the signature is not 96 bytes of Base64";
            var body = Body(lines, 7);
            return key.Verifies(body, signature) ? null : "the signature does not verify";
        }

        // The record's lines, a trailing carriage return dropped from each; null when it is not 7-bit text.
        private static string[]? Lines(ReadOnlySpan<byte> record)
        {
            var lines = new string?[MaxLines];
            var count = 0;
            var start = 0;
            for (var i = 0; i <= record.Length; i++)
            {
                if (i < record.Length && record[i] > 0x7F)
                    return null;
                if (i < record.Length && record[i] != '\n')
                    continue;
                var end = i > start && record[i - 1] == '\r' ? i - 1 : i;
                if (i == record.Length && end == start)
                    break;                          // the text's last newline leaves nothing after it
                if (count == MaxLines)
                    return null;
                var chars = new char[end - start];
                for (var j = start; j < end; j++)
                    chars[j - start] = (char)record[j];
                lines[count++] = new string(chars);
                start = i + 1;
            }

            var result = new string[count];
            for (var i = 0; i < count; i++)
                result[i] = lines[i]!;
            return result;
        }

        // Lines [0, count) each followed by a newline: what was signed.
        private static byte[] Body(string[] lines, int count)
        {
            var length = 0;
            for (var i = 0; i < count; i++)
                length += lines[i].Length + 1;
            var body = new byte[length];
            var at = 0;
            for (var i = 0; i < count; i++)
            {
                for (var j = 0; j < lines[i].Length; j++)
                    body[at++] = (byte)lines[i][j];
                body[at++] = (byte)'\n';
            }

            return body;
        }
    }
}
