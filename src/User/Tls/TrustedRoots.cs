#nullable enable

using System;
using System.Collections.Generic;

namespace DotKernel.Tls
{
    /// <summary>An authority that is believed without another's word (RFC 5280 §6.1.1 (d), #93).</summary>
    public sealed class TrustedRoot
    {
        private TrustedRoot(CertificateKey key, long notAfter, long lastIssue)
        {
            Key = key;
            NotAfter = notAfter;
            LastIssue = lastIssue;
        }

        internal CertificateKey Key { get; }

        /// <summary>Until when it is believed, in seconds since 1970.</summary>
        internal long NotAfter { get; }

        /// <summary>The latest beginning of a server's certificate under it that is believed: how an authority is let go of without a break.</summary>
        internal long LastIssue { get; }

        internal NameConstraints? Constraints { get; private set; }

        /// <summary>Null when its key is of a kind that is not taken.</summary>
        /// <param name="keyInfo">Its key as a SubjectPublicKeyInfo.</param>
        public static TrustedRoot? Create(byte[] keyInfo, long notAfter, long lastIssue = long.MaxValue) =>
            CertificateKey.FromInfo(keyInfo) is { } key ? new TrustedRoot(key, notAfter, lastIssue) : null;

        internal static TrustedRoot? From(Certificate certificate) =>
            certificate.Key == null ? null : new TrustedRoot(certificate.Key, certificate.NotAfter, long.MaxValue) { Constraints = certificate.Constraints };
    }

    /// <summary>Whose word counts.</summary>
    public interface ITrustedRoots
    {
        /// <summary>The root at <paramref name="index"/> of those by that name; null past the last. Few names have more than one.</summary>
        /// <param name="subject">As <see cref="Certificate.Issuer"/> has it.</param>
        TrustedRoot? Find(byte[] subject, int index);
    }

    /// <summary>Roots that a program brings along, for instance the one of its own server. Nobody else's word counts then.</summary>
    public sealed class RootList : ITrustedRoots
    {
        private readonly List<Certificate> _certificates = new List<Certificate>();

        public int Count => _certificates.Count;

        /// <summary>False when it is no authority's certificate with a key that is taken.</summary>
        public bool Add(ReadOnlySpan<byte> encoded)
        {
            var certificate = Certificate.Read(encoded);
            if (certificate == null || !certificate.CanBeRoot)
                return false;
            _certificates.Add(certificate);
            return true;
        }

        /// <summary>Those in a text (RFC 7468). False when it has none, or one that <see cref="Add"/> does not take; those before that one are there.</summary>
        public bool AddPem(string text)
        {
            if (Pem.Certificates(text) is not { } certificates)
                return false;
            foreach (var each in certificates)
            {
                if (!Add(each))
                    return false;
            }

            return true;
        }

        public TrustedRoot? Find(byte[] subject, int index)
        {
            foreach (var each in _certificates)
            {
                if (each.Subject.AsSpan().SequenceEqual(subject) && index-- == 0)
                    return TrustedRoot.From(each);
            }

            return null;
        }
    }
}
