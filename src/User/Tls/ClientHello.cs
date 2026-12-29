#nullable enable

using System;

namespace DotKernel.Tls
{
    /// <summary>The numbers of messages and extensions (RFC 8446 §4, §4.2).</summary>
    internal static class Handshake
    {
        public const byte ClientHello = 1;
        public const byte ServerHello = 2;
        public const byte NewSessionTicket = 4;
        public const byte EncryptedExtensions = 8;
        public const byte Certificate = 11;
        public const byte CertificateRequest = 13;
        public const byte CertificateVerify = 15;
        public const byte Finished = 20;
        public const byte KeyUpdate = 24;
        public const byte MessageHash = 254;

        public const int HeaderBytes = 4;

        public const int ServerNameExtension = 0;
        public const int SupportedGroups = 10;
        public const int SignatureAlgorithms = 13;
        public const int Protocols = 16;
        public const int SupportedVersions = 43;
        public const int Cookie = 44;
        public const int KeyShare = 51;

        public const int LegacyVersion = 0x0303;
        public const int Version13 = 0x0304;
        public const int X25519 = 0x001D;
    }

    /// <summary>What a client begins with (RFC 8446 §4.1.2, #93). It has only what the server needs: nothing here tells one machine from another.</summary>
    internal sealed class ClientHello
    {
        public const int RandomBytes = 32;

        // The ones that TLS takes from the server itself, best first, then PKCS #1 v1.5, which only certificates may have.
        private static readonly ushort[] s_schemes = { 0x0807, 0x0403, 0x0503, 0x0804, 0x0805, 0x0806, 0x0401, 0x0501, 0x0601 };
        private const int SchemesForHandshakes = 6;

        private readonly byte[] _random;
        private readonly byte[] _publicKey;
        private readonly string _name;
        private readonly string[] _protocols;

        /// <param name="random">32 bytes.</param>
        /// <param name="sessionId">32 more, so that it looks like the older versions to what is in between (§D.4).</param>
        /// <param name="name">Empty for a server that is known by its address.</param>
        public ClientHello(byte[] random, byte[] sessionId, byte[] publicKey, string name, string[] protocols)
        {
            _random = random;
            SessionId = sessionId;
            _publicKey = publicKey;
            _name = name;
            _protocols = protocols;
        }

        public byte[] SessionId { get; }

        public static bool IsForHandshakes(int scheme)
        {
            for (var i = 0; i < SchemesForHandshakes; i++)
            {
                if (s_schemes[i] == scheme)
                    return true;
            }

            return false;
        }

        /// <param name="cookie">What a server wants to have back before it goes on; else empty.</param>
        public byte[] Encode(ReadOnlySpan<byte> cookie)
        {
            var to = new ByteQueue();
            to.AppendByte(Handshake.ClientHello);
            var message = to.BeginLength(3);
            to.AppendNumber(Handshake.LegacyVersion, 2);
            to.Append(_random);
            to.AppendByte((byte)SessionId.Length);
            to.Append(SessionId);
            to.AppendNumber(2 * CipherSuite.All.Length, 2);
            foreach (var suite in CipherSuite.All)
                to.AppendNumber(suite, 2);
            to.AppendNumber(0x0100, 2);                     // one way to compress: not at all

            var extensions = to.BeginLength(2);
            if (_name.Length != 0)
            {
                var body = Begin(to, Handshake.ServerNameExtension);
                var list = to.BeginLength(2);
                to.AppendByte(0);                           // a host's
                var name = to.BeginLength(2);
                KeySchedule.AppendText(to, _name);
                to.EndLength(name, 2);
                to.EndLength(list, 2);
                to.EndLength(body, 2);
            }

            AppendList(to, Handshake.SupportedGroups, new ushort[] { Handshake.X25519 }, 2);
            AppendList(to, Handshake.SignatureAlgorithms, s_schemes, 2);
            if (_protocols.Length != 0)
            {
                var body = Begin(to, Handshake.Protocols);
                var list = to.BeginLength(2);
                foreach (var each in _protocols)
                {
                    to.AppendByte((byte)each.Length);
                    KeySchedule.AppendText(to, each);
                }

                to.EndLength(list, 2);
                to.EndLength(body, 2);
            }

            AppendList(to, Handshake.SupportedVersions, new ushort[] { Handshake.Version13 }, 1);
            if (cookie.Length != 0)
            {
                var body = Begin(to, Handshake.Cookie);
                to.AppendNumber(cookie.Length, 2);
                to.Append(cookie);
                to.EndLength(body, 2);
            }

            var share = Begin(to, Handshake.KeyShare);
            var shares = to.BeginLength(2);
            to.AppendNumber(Handshake.X25519, 2);
            to.AppendNumber(_publicKey.Length, 2);
            to.Append(_publicKey);
            to.EndLength(shares, 2);
            to.EndLength(share, 2);

            to.EndLength(extensions, 2);
            to.EndLength(message, 3);
            return to.Bytes.ToArray();
        }

        private static int Begin(ByteQueue to, int extension)
        {
            to.AppendNumber(extension, 2);
            return to.BeginLength(2);
        }

        private static void AppendList(ByteQueue to, int extension, ushort[] values, int lengthBytes)
        {
            var body = Begin(to, extension);
            var list = to.BeginLength(lengthBytes);
            foreach (var each in values)
                to.AppendNumber(each, 2);
            to.EndLength(list, lengthBytes);
            to.EndLength(body, 2);
        }
    }
}
