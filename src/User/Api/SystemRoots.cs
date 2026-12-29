#nullable enable
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.Tls;

namespace DotKernel.Api
{
    /// <summary>The authorities that the system trusts, with what the owner changed (#93): asked for one by one, by the name that a certificate has.</summary>
    internal sealed class SystemRoots : ITrustedRoots
    {
        private readonly INativeApi _api;

        public SystemRoots(INativeApi api) => _api = api;

        /// <summary>Why one could not be asked for; Ok when all could.</summary>
        public Status Status { get; private set; }

        public TrustedRoot? Find(byte[] subject, int index)
        {
            var status = _api.TrustedRoot(Sha256.Hash(subject), (uint)index, out var key, out var notAfter, out var lastIssue);
            if (status == Status.Ok)
                return TrustedRoot.Create(key, (long)notAfter, (long)lastIssue);
            if (status != Status.NotFound)
                Status = status;
            return null;
        }
    }
}
