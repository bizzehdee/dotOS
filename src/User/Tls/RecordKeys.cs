#nullable enable

using System;
using DotKernel.Crypto;

namespace DotKernel.Tls
{
    /// <summary>One direction's keys, and the number of the next record under them (RFC 8446 §5.2, §5.3, #93). No number is used twice: that is what the cipher stands on.</summary>
    internal sealed class RecordKeys
    {
        public const int HeaderBytes = 5;
        public const int MaxContentBytes = 16384;
        public const int MaxSealedBytes = MaxContentBytes + 256;

        private const int Version = 0x0303;

        private readonly ushort _suite;
        private readonly byte[] _nonce = new byte[Aead.NonceBytes];
        private byte[] _secret;
        private byte[] _iv = Array.Empty<byte>();
        private Aead? _aead;

        public RecordKeys(ushort suite, byte[] secret)
        {
            _suite = suite;
            _secret = secret;
            Start();
        }

        /// <summary>How many were made or read under these keys.</summary>
        public ulong Records { get; private set; }

        /// <summary>The keys after these (§7.2). From them nobody can find the ones before.</summary>
        public void Update()
        {
            var hash = CipherSuite.Hash(_suite);
            var next = KeySchedule.Expand(hash, _secret, "traffic upd", default, Hashes.Bytes(hash));
            Clear();
            _secret = next;
            Start();
        }

        /// <param name="content">At most <see cref="MaxContentBytes"/>.</param>
        public void Seal(byte type, ReadOnlySpan<byte> content, ByteQueue to)
        {
            var length = content.Length + 1 + Aead.TagBytes;
            var record = to.Extend(HeaderBytes + length);
            record[0] = TlsRecord.ApplicationData;
            record[1] = Version >> 8;
            record[2] = Version & 0xFF;
            record[3] = (byte)(length >> 8);
            record[4] = (byte)length;
            var body = record.Slice(HeaderBytes);
            content.CopyTo(body);
            body[content.Length] = type;
            NextNonce();
            _aead!.TrySeal(_nonce, record.Slice(0, HeaderBytes), body.Slice(0, content.Length + 1), body);
        }

        /// <summary>Decrypts a record in its place, whose content is then after its header.</summary>
        /// <returns>False when it is not from the other side, or not the next.</returns>
        public bool TryOpen(Span<byte> record, out byte type, out int contentBytes)
        {
            type = 0;
            contentBytes = 0;
            var body = record.Slice(HeaderBytes);
            NextNonce();
            if (body.Length <= Aead.TagBytes || !_aead!.TryOpen(_nonce, record.Slice(0, HeaderBytes), body, body.Slice(0, body.Length - Aead.TagBytes)))
                return false;
            // Zeros may hide how long it is. The type is before them; it stays 0 when there is nothing else.
            var at = body.Length - Aead.TagBytes - 1;
            while (at > 0 && body[at] == 0)
                at--;
            type = body[at];
            contentBytes = at;
            return true;
        }

        public void Clear()
        {
            Array.Clear(_secret, 0, _secret.Length);
            Array.Clear(_iv, 0, _iv.Length);
            _aead?.Clear();
        }

        private void Start()
        {
            var hash = CipherSuite.Hash(_suite);
            var key = KeySchedule.Expand(hash, _secret, "key", default, CipherSuite.KeyBytes(_suite));
            _iv = KeySchedule.Expand(hash, _secret, "iv", default, Aead.NonceBytes);
            _aead = CipherSuite.Create(_suite, key);
            Array.Clear(key, 0, key.Length);
            Records = 0;
        }

        private void NextNonce()
        {
            for (var i = 0; i < Aead.NonceBytes; i++)
            {
                var shift = 8 * (Aead.NonceBytes - 1 - i);
                _nonce[i] = (byte)(_iv[i] ^ (shift < 64 ? (byte)(Records >> shift) : 0));
            }

            Records++;
        }
    }

    /// <summary>What a record holds (RFC 8446 §5.1).</summary>
    internal static class TlsRecord
    {
        public const byte ChangeCipherSpec = 20;
        public const byte Alert = 21;
        public const byte Handshake = 22;
        public const byte ApplicationData = 23;
    }
}
