#nullable enable

using System;
using System.Collections.Generic;

namespace DotKernel.Tls
{
    /// <summary>
    /// A certificate (RFC 5280 §4.1, #93), read but not checked: whether it is to be believed says <see cref="CertificateChain"/>. Names are compared as bytes, so an
    /// authority must write its own the same way everywhere, as those for the web do.
    /// </summary>
    public sealed class Certificate
    {
        /// <summary>The longest that is read.</summary>
        public const int MaxBytes = 64 * 1024;

        private const int Version3 = 2;
        private const int MaxDisplayed = 80;
        private const int MaxNames = 4096;                  // some servers have hundreds

        // Extensions, all under id-ce (2.5.29).
        private const byte KeyUsage = 15;
        private const byte SubjectAltName = 17;
        private const byte BasicConstraints = 19;
        private const byte NameConstraintsExtension = 30;
        private const byte ExtendedKeyUsage = 37;

        private const byte CertificateSignBit = 0x04;       // of the first byte, whose highest bit is number 0
        private const byte DigitalSignatureBit = 0x80;

        private static readonly byte[] s_serverAuthentication = { 0x2B, 6, 1, 5, 5, 7, 3, 1 };
        private static readonly byte[] s_commonName = { 0x55, 4, 3 };
        private static readonly byte[] s_anyUsage = { 0x55, 0x1D, 37, 0 };

        private readonly List<string> _names = new List<string>();
        private readonly List<byte[]> _addresses = new List<byte[]>();
        private readonly List<byte> _otherNames = new List<byte>();

        private Certificate(byte[] encoded) => Encoded = encoded;

        /// <summary>The certificate as it came.</summary>
        public byte[] Encoded { get; }

        /// <summary>The name of whom it is for, with its tag.</summary>
        public byte[] Subject { get; private set; } = Array.Empty<byte>();

        /// <summary>The name of the authority that signed it.</summary>
        public byte[] Issuer { get; private set; } = Array.Empty<byte>();

        /// <summary>Its key as a SubjectPublicKeyInfo.</summary>
        public byte[] KeyInfo { get; private set; } = Array.Empty<byte>();

        /// <summary>From when it is valid, in seconds since 1970.</summary>
        public long NotBefore { get; private set; }

        /// <summary>Until when, that second included.</summary>
        public long NotAfter { get; private set; }

        /// <summary>Whether it is an authority's, with a key that is taken and nothing in it that is not understood.</summary>
        public bool CanBeRoot => IsAuthority && Key != null && !HasUnknown;

        /// <summary>Whether it is good only for some names.</summary>
        public bool HasNameConstraints => Constraints != null;

        /// <summary>What to call it when somebody reads it: the common name in the subject, or else the last part of it. ASCII alone, and not too long.</summary>
        public string DisplayName { get; private set; } = string.Empty;

        /// <summary>The names of hosts that it is for, in small letters, some with a star for the first part.</summary>
        internal List<string> Names => _names;

        /// <summary>The addresses that it is for.</summary>
        internal List<byte[]> Addresses => _addresses;

        /// <summary>The tags of what else it is for.</summary>
        internal List<byte> OtherNames => _otherNames;

        internal bool HasSubject => Subject.Length > 2;

        internal bool IsSelfIssued => Subject.AsSpan().SequenceEqual(Issuer);

        /// <summary>Whether it is an authority's.</summary>
        internal bool IsAuthority { get; private set; }

        /// <summary>How many authorities may be between it and a server's certificate; -1 for any number.</summary>
        internal int PathLength { get; private set; } = -1;

        internal bool MaySignCertificates { get; private set; } = true;

        internal bool MaySignHandshakes { get; private set; } = true;

        /// <summary>Whether its extensions let it be a server's; without a word on it, yes.</summary>
        internal bool IsForServers { get; private set; } = true;

        /// <summary>The same for the certificates under an authority, where "any use" counts too.</summary>
        internal bool IsForAuthoritiesOfServers { get; private set; } = true;

        internal NameConstraints? Constraints { get; private set; }

        /// <summary>Whether it says something that must be understood, and is not.</summary>
        internal bool HasUnknown { get; private set; }

        /// <summary>Null for a key of a kind that is not taken.</summary>
        internal CertificateKey? Key { get; private set; }

        internal SignatureMethod Method { get; private set; }

        internal byte[] Signature { get; private set; } = Array.Empty<byte>();

        internal byte[] Signed { get; private set; } = Array.Empty<byte>();

        /// <summary>Null for what is no certificate.</summary>
        public static Certificate? Read(ReadOnlySpan<byte> encoded)
        {
            if (encoded.Length > MaxBytes)
                return null;
            var certificate = new Certificate(encoded.ToArray());
            return certificate.TryRead() ? certificate : null;
        }

        /// <summary>Each byte as a character.</summary>
        internal static string Text(ReadOnlySpan<byte> bytes)
        {
            var letters = new char[bytes.Length];
            for (var i = 0; i < letters.Length; i++)
                letters[i] = (char)bytes[i];
            return new string(letters);
        }

        private bool TryRead()
        {
            var reader = new DerReader(Encoded);
            if (!reader.TryRead(DerReader.Sequence, out var parts) || !reader.IsAtEnd
                || !parts.TryRead(DerReader.Sequence, out var body, out var signed)
                || !parts.TryRead(DerReader.Sequence, out _, out var algorithm)
                || !parts.TryReadBits(out var signature, out var unused) || unused != 0 || !parts.IsAtEnd)
                return false;
            Signed = signed.Bytes.ToArray();
            Signature = signature.Bytes.ToArray();
            Method = SignatureMethod.FromCertificate(algorithm.Bytes);

            var version = 0;
            if (body.IsNext(DerReader.Constructed | 0)
                && (!body.TryRead(DerReader.Constructed | 0, out var number) || !number.TryReadSmallNumber(out version) || !number.IsAtEnd || version is 0 or > Version3))
                return false;
            // Serial numbers should be positive, and some are not.
            if (!body.TryRead(DerReader.Integer, out var serial) || serial.IsAtEnd
                || !body.TryRead(DerReader.Sequence, out _, out var sameAlgorithm) || !sameAlgorithm.Bytes.SequenceEqual(algorithm.Bytes)
                || !body.TryRead(DerReader.Sequence, out _, out var issuer)
                || !body.TryRead(DerReader.Sequence, out var validity) || !validity.TryReadTime(out var from) || !validity.TryReadTime(out var until) || !validity.IsAtEnd
                || !body.TryRead(DerReader.Sequence, out _, out var subject)
                || !body.TryRead(DerReader.Sequence, out _, out var key))
                return false;
            Issuer = issuer.Bytes.ToArray();
            Subject = subject.Bytes.ToArray();
            DisplayName = NameIn(Subject);
            NotBefore = from;
            NotAfter = until;
            KeyInfo = key.Bytes.ToArray();
            Key = CertificateKey.FromInfo(KeyInfo);
            // Two numbers that nobody uses.
            for (byte tag = DerReader.Primitive | 1; tag <= (DerReader.Primitive | 2); tag++)
            {
                if (body.IsNext(tag) && !body.TryRead(tag, out _))
                    return false;
            }

            if (body.IsAtEnd)
                return true;
            return version == Version3 && body.TryRead(DerReader.Constructed | 3, out var outer) && body.IsAtEnd
                && outer.TryRead(DerReader.Sequence, out var extensions) && outer.IsAtEnd && TryReadExtensions(extensions);
        }

        private static string NameIn(byte[] subject)
        {
            var name = string.Empty;
            var reader = new DerReader(subject);
            if (!reader.TryRead(DerReader.Sequence, out var parts))
                return name;
            while (parts.TryRead(DerReader.Set, out var set) && set.TryRead(DerReader.Sequence, out var part) && part.TryRead(DerReader.ObjectIdentifier, out var type)
                && part.TryReadAny(out _, out var value, out _))
            {
                var bytes = value.Bytes;
                var letters = new char[Math.Min(bytes.Length, MaxDisplayed)];
                for (var i = 0; i < letters.Length; i++)
                    letters[i] = bytes[i] is >= (byte)' ' and <= (byte)'~' ? (char)bytes[i] : '?';

                name = new string(letters);
                if (type.Bytes.SequenceEqual(s_commonName))
                    break;
            }

            return name;
        }

        private bool TryReadExtensions(DerReader extensions)
        {
            if (extensions.IsAtEnd)
                return false;
            var seen = new List<byte[]>();
            while (!extensions.IsAtEnd)
            {
                var isCritical = false;
                if (!extensions.TryRead(DerReader.Sequence, out var extension) || !extension.TryRead(DerReader.ObjectIdentifier, out var name)
                    || (extension.IsNext(DerReader.Boolean) && (!extension.TryReadBoolean(out isCritical) || !isCritical))
                    || !extension.TryRead(DerReader.OctetString, out var value) || !extension.IsAtEnd)
                    return false;
                var id = name.Bytes;
                foreach (var each in seen)
                {
                    if (id.SequenceEqual(each))
                        return false;                       // which of the two would count?
                }

                seen.Add(id.ToArray());
                if (id.Length != 3 || id[0] != 0x55 || id[1] != 0x1D)
                {
                    HasUnknown |= isCritical;
                    continue;
                }

                switch (id[2])
                {
                    case BasicConstraints:
                        if (!TryReadBasic(value))
                            return false;
                        break;
                    case KeyUsage:
                        if (!value.TryReadBits(out var bits, out _) || !value.IsAtEnd)
                            return false;
                        var first = bits.IsAtEnd ? (byte)0 : bits.Bytes[0];
                        MaySignCertificates = (first & CertificateSignBit) != 0;
                        MaySignHandshakes = (first & DigitalSignatureBit) != 0;
                        break;
                    case ExtendedKeyUsage:
                        if (!TryReadUses(value))
                            return false;
                        break;
                    case SubjectAltName:
                        if (!TryReadNames(value))
                            return false;
                        break;
                    case NameConstraintsExtension:
                        Constraints = Tls.NameConstraints.Read(value);
                        if (Constraints == null)
                            return false;
                        break;
                    default:
                        HasUnknown |= isCritical;
                        break;
                }
            }

            return true;
        }

        private bool TryReadBasic(DerReader value)
        {
            var isAuthority = false;
            if (!value.TryRead(DerReader.Sequence, out var basic) || !value.IsAtEnd
                || (basic.IsNext(DerReader.Boolean) && (!basic.TryReadBoolean(out isAuthority) || !isAuthority)))
                return false;
            IsAuthority = isAuthority;
            if (basic.IsAtEnd)
                return true;
            if (!isAuthority || !basic.TryReadSmallNumber(out var length))
                return false;
            PathLength = length;
            return basic.IsAtEnd;
        }

        private bool TryReadUses(DerReader value)
        {
            if (!value.TryRead(DerReader.Sequence, out var uses) || !value.IsAtEnd || uses.IsAtEnd)
                return false;
            var isAny = IsForServers = false;
            while (!uses.IsAtEnd)
            {
                if (!uses.TryRead(DerReader.ObjectIdentifier, out var use))
                    return false;
                IsForServers |= use.Bytes.SequenceEqual(s_serverAuthentication);
                isAny |= use.Bytes.SequenceEqual(s_anyUsage);
            }

            IsForAuthoritiesOfServers = IsForServers || isAny;
            return true;
        }

        private bool TryReadNames(DerReader value)
        {
            if (!value.TryRead(DerReader.Sequence, out var names) || !value.IsAtEnd || names.IsAtEnd)
                return false;
            for (var count = 0; !names.IsAtEnd; count++)
            {
                if (count == MaxNames || !names.TryReadAny(out var tag, out var name, out _))
                    return false;
                if (tag == Tls.NameConstraints.DnsName)
                    _names.Add(ServerName.Normal(Text(name.Bytes)));
                else if (tag != Tls.NameConstraints.Address)
                    _otherNames.Add(tag);
                else if (name.Bytes.Length is 4 or 16)
                    _addresses.Add(name.Bytes.ToArray());
                else
                    return false;
            }

            return true;
        }
    }
}
