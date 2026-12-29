#nullable enable

using System;
using System.Collections.Generic;

namespace DotKernel.Tls
{
    /// <summary>Why a server's certificate is not believed (#93).</summary>
    public enum CertificateProblem : byte
    {
        None,

        /// <summary>It, or one that came with it, cannot be read.</summary>
        Malformed,

        /// <summary>What time it is was not known, so neither whether the certificate is valid.</summary>
        NoClock,
        NotYetValid,
        Expired,

        /// <summary>It is somebody else's.</summary>
        WrongName,

        /// <summary>It is for another use, or its key is of a kind that is not taken.</summary>
        WrongUse,

        /// <summary>It says something that must be understood, and is not.</summary>
        UnknownExtension,

        /// <summary>No authority that is trusted stands behind it.</summary>
        NotTrusted,

        /// <summary>A signature is wrong, or made in a way that is not taken.</summary>
        BadSignature,

        /// <summary>Somebody signed a certificate who may not, or not that one.</summary>
        NotAllowed,
    }

    /// <summary>
    /// Whether a server is who it says, by the certificates that it sent (RFC 5280 §6.1, #93). They may be in any order and have some too many, so every way from the
    /// server's to a root is tried, within bounds. Whether a certificate was revoked is not asked.
    /// </summary>
    public static class CertificateChain
    {
        /// <summary>More than the server's own are not looked at past this many.</summary>
        public const int MaxCertificates = 16;

        private const int MaxAuthorities = 8;               // between the server's and the root
        private const int MaxSignatures = 64;               // each takes time, and the server says how many there are
        private const int MaxRootsOfOneName = 8;
        private const long MaxComparisons = 250_000;        // of names with what an authority may sign, before any signature shows whose certificates they are

        /// <param name="certificates">The server's own first.</param>
        /// <param name="unixSeconds">What time it is; 0 when nobody knows.</param>
        public static CertificateProblem Check(List<byte[]> certificates, ServerName name, ITrustedRoots roots, long unixSeconds)
        {
            if (certificates.Count == 0 || Certificate.Read(certificates[0]) is not { } server)
                return CertificateProblem.Malformed;
            if (unixSeconds <= 0)
                return CertificateProblem.NoClock;
            if (server.HasUnknown)
                return CertificateProblem.UnknownExtension;
            if (!name.IsIn(server))
                return CertificateProblem.WrongName;
            if (server.Key == null || !server.IsForServers || !server.MaySignHandshakes)
                return CertificateProblem.WrongUse;
            var time = CheckTime(server, unixSeconds);
            if (time != CertificateProblem.None)
                return time;

            var others = new List<Certificate>();
            for (var i = 1; i < certificates.Count && i < MaxCertificates; i++)
            {
                // One that cannot be read may be one that is not needed.
                if (Certificate.Read(certificates[i]) is { } other)
                    others.Add(other);
            }

            var search = new Search(others, roots, unixSeconds);
            search.Path.Add(server);
            return search.Continue() ? CertificateProblem.None : search.Problem;
        }

        private static CertificateProblem CheckTime(Certificate certificate, long now) =>
            now < certificate.NotBefore ? CertificateProblem.NotYetValid : now > certificate.NotAfter ? CertificateProblem.Expired : CertificateProblem.None;

        private sealed class Search
        {
            private readonly List<Certificate> _others;
            private readonly ITrustedRoots _roots;
            private readonly long _now;
            private int _signatures;
            private long _comparisons;

            public Search(List<Certificate> others, ITrustedRoots roots, long now)
            {
                _others = others;
                _roots = roots;
                _now = now;
            }

            /// <summary>From the server's certificate up.</summary>
            public List<Certificate> Path { get; } = new List<Certificate>();

            /// <summary>What was wrong with the way that came furthest; the first such.</summary>
            public CertificateProblem Problem { get; private set; } = CertificateProblem.NotTrusted;

            public bool Continue()
            {
                var last = Path[Path.Count - 1];
                for (var i = 0; i < MaxRootsOfOneName && _roots.Find(last.Issuer, i) is { } root; i++)
                {
                    var problem = CheckRoot(root, last);
                    if (problem == CertificateProblem.None)
                        return true;
                    Note(problem);
                }

                if (Path.Count > MaxAuthorities)
                    return false;
                foreach (var each in _others)
                {
                    if (!each.Subject.AsSpan().SequenceEqual(last.Issuer) || IsInPath(each))
                        continue;
                    var problem = CheckAuthority(each, last);
                    if (problem != CertificateProblem.None)
                    {
                        Note(problem);
                        continue;
                    }

                    Path.Add(each);
                    if (Continue())
                        return true;
                    Path.RemoveAt(Path.Count - 1);
                }

                return false;
            }

            private void Note(CertificateProblem problem)
            {
                if (Problem == CertificateProblem.NotTrusted)
                    Problem = problem;
            }

            // By key and name: a loop would come back to the same authority in another certificate.
            private bool IsInPath(Certificate certificate)
            {
                foreach (var each in Path)
                {
                    if (each.KeyInfo.AsSpan().SequenceEqual(certificate.KeyInfo) && each.Subject.AsSpan().SequenceEqual(certificate.Subject))
                        return true;
                }

                return false;
            }

            private CertificateProblem CheckRoot(TrustedRoot root, Certificate last)
            {
                if (_now > root.NotAfter)
                    return CertificateProblem.Expired;
                if (Path[0].NotBefore > root.LastIssue)
                    return CertificateProblem.NotTrusted;
                if (root.Constraints is { } constraints && !AreAllowed(constraints))
                    return CertificateProblem.NotAllowed;
                return CheckSignature(root.Key, last);
            }

            private CertificateProblem CheckAuthority(Certificate authority, Certificate last)
            {
                if (authority.HasUnknown)
                    return CertificateProblem.UnknownExtension;
                if (!authority.IsAuthority || !authority.MaySignCertificates || !authority.IsForAuthoritiesOfServers || authority.Key == null)
                    return CertificateProblem.NotAllowed;
                if (authority.PathLength >= 0 && AuthoritiesInPath() > authority.PathLength)
                    return CertificateProblem.NotAllowed;
                var time = CheckTime(authority, _now);
                if (time != CertificateProblem.None)
                    return time;
                if (authority.Constraints is { } constraints && !AreAllowed(constraints))
                    return CertificateProblem.NotAllowed;
                return CheckSignature(authority.Key, last);
            }

            // Certificates of an authority to itself, with which it changes its key, do not count.
            private int AuthoritiesInPath()
            {
                var count = 0;
                for (var i = 1; i < Path.Count; i++)
                {
                    if (!Path[i].IsSelfIssued)
                        count++;
                }

                return count;
            }

            private bool AreAllowed(NameConstraints constraints)
            {
                for (var i = 0; i < Path.Count; i++)
                {
                    if (i != 0 && Path[i].IsSelfIssued)
                        continue;
                    _comparisons += constraints.Comparisons(Path[i]);
                    if (_comparisons > MaxComparisons || !constraints.Allows(Path[i]))
                        return false;
                }

                return true;
            }

            private CertificateProblem CheckSignature(CertificateKey key, Certificate signed) =>
                ++_signatures <= MaxSignatures && key.Verifies(signed.Method, false, signed.Signed, signed.Signature) ? CertificateProblem.None : CertificateProblem.BadSignature;
        }
    }
}
