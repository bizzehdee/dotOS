#nullable enable

using System;
using System.Collections.Generic;

namespace DotKernel.Tls
{
    /// <summary>Whether the server is who it should be. An interface for the tests alone, which replay handshakes with keys that are too short today (RFC 8448, #93).</summary>
    internal interface IServerProof
    {
        CertificateProblem Check(List<byte[]> certificates);

        /// <summary>Whether the server's key signed this; after <see cref="Check"/> found nothing.</summary>
        bool Verifies(ushort scheme, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature);
    }

    internal sealed class ServerProof : IServerProof
    {
        private readonly ServerName _name;
        private readonly ITrustedRoots _roots;
        private readonly long _unixSeconds;
        private CertificateKey? _key;

        public ServerProof(ServerName name, ITrustedRoots roots, long unixSeconds)
        {
            _name = name;
            _roots = roots;
            _unixSeconds = unixSeconds;
        }

        public CertificateProblem Check(List<byte[]> certificates)
        {
            var problem = CertificateChain.Check(certificates, _name, _roots, _unixSeconds);
            if (problem == CertificateProblem.None)
                _key = Certificate.Read(certificates[0])?.Key;
            return problem;
        }

        public bool Verifies(ushort scheme, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) =>
            _key != null && _key.Verifies(SignatureMethod.FromScheme(scheme), true, data, signature);
    }
}
