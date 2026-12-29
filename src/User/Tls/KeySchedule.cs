#nullable enable

using System;
using DotKernel.Crypto;

namespace DotKernel.Tls
{
    /// <summary>The secrets of a connection (RFC 8446 §7.1, #93), one made of the other. What is no longer needed is cleared.</summary>
    internal sealed class KeySchedule
    {
        private const string Prefix = "tls13 ";

        private readonly HashKind _hash;
        private byte[] _secret;

        public KeySchedule(HashKind hash)
        {
            _hash = hash;
            // There is never a key from before.
            _secret = Hkdf.Extract(hash, default, new byte[Hashes.Bytes(hash)]);
        }

        /// <summary>From the early secret to the handshake's.</summary>
        public void MixIn(ReadOnlySpan<byte> shared)
        {
            var salt = Derive("derived", Hashes.Hash(_hash, default));
            Array.Clear(_secret, 0, _secret.Length);
            _secret = Hkdf.Extract(_hash, salt, shared);
            Array.Clear(salt, 0, salt.Length);
        }

        /// <summary>From the handshake's to the master secret.</summary>
        public void Advance() => MixIn(new byte[Hashes.Bytes(_hash)]);

        /// <summary>A secret for one use, bound to what was said so far.</summary>
        public byte[] Derive(string label, ReadOnlySpan<byte> transcriptHash) => Expand(_hash, _secret, label, transcriptHash, Hashes.Bytes(_hash));

        /// <summary>What a side's Finished has to have (§4.4.4).</summary>
        public static byte[] FinishedTag(HashKind hash, byte[] trafficSecret, ReadOnlySpan<byte> transcriptHash)
        {
            var key = Expand(hash, trafficSecret, "finished", default, Hashes.Bytes(hash));
            var tag = hash == HashKind.Sha384 ? HmacSha384.Tag(key, transcriptHash) : HmacSha256.Tag(key, transcriptHash);
            Array.Clear(key, 0, key.Length);
            return tag;
        }

        /// <summary>HKDF-Expand-Label.</summary>
        public static byte[] Expand(HashKind hash, byte[] secret, string label, ReadOnlySpan<byte> context, int length)
        {
            var info = new ByteQueue();
            info.AppendNumber(length, 2);
            info.AppendByte((byte)(Prefix.Length + label.Length));
            AppendText(info, Prefix);
            AppendText(info, label);
            info.AppendByte((byte)context.Length);
            info.Append(context);
            var output = new byte[length];
            Hkdf.TryExpand(hash, secret, info.Bytes, output);   // never longer than it can be
            return output;
        }

        public void Clear() => Array.Clear(_secret, 0, _secret.Length);

        internal static void AppendText(ByteQueue to, string text)
        {
            foreach (var each in text.AsSpan())
                to.AppendByte((byte)each);
        }
    }
}
