#nullable enable

namespace DotKernel.Tls
{
    /// <summary>Why a connection failed (#93).</summary>
    public readonly struct TlsFailure
    {
        public TlsFailure(TlsProblem problem, CertificateProblem certificate, byte alert)
        {
            Problem = problem;
            Certificate = certificate;
            Alert = alert;
        }

        public TlsProblem Problem { get; }

        public CertificateProblem Certificate { get; }

        /// <summary>The number of the alert, as RFC 8446 §6 has them.</summary>
        public byte Alert { get; }

        /// <summary>The reason for whoever sits before the screen, as the rest of a sentence about the server; empty when there is none.</summary>
        public string Describe() => Problem switch
        {
            TlsProblem.None => string.Empty,
            TlsProblem.OldVersion => "has only old versions of TLS, which are not used",
            TlsProblem.Refused => "refused, with alert " + ((uint)Alert).ToString(),
            TlsProblem.Protocol => "does not speak TLS as it should",
            TlsProblem.Damaged => "sent something that was changed on the way",
            TlsProblem.CutShort => "ended the connection too early",
            _ => Certificate switch
            {
                CertificateProblem.Malformed => "has a certificate that cannot be read",
                CertificateProblem.NoClock => "cannot be checked, as nobody knows what time it is",
                CertificateProblem.NotYetValid => "has a certificate that is not valid yet; is the clock right?",
                CertificateProblem.Expired => "has a certificate that is no longer valid",
                CertificateProblem.WrongName => "has a certificate for another name",
                CertificateProblem.WrongUse => "has a certificate that is not for a server, or has a key that is too weak",
                CertificateProblem.UnknownExtension => "has a certificate with a condition that is not understood",
                CertificateProblem.NotTrusted => "has a certificate of an authority that is not trusted",
                CertificateProblem.BadSignature => "has a certificate with a wrong signature",
                _ => "has a certificate of somebody who may not give it",
            },
        };
    }
}
