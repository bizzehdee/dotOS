using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Name
{
    /// <summary>
    /// The identities Name mints (#49): fresh badges, from <see cref="NameBadges.FirstMinted"/> upwards, for delegators only.
    /// A minted badge is never 0, never has the delegator bit, and is never handed out twice. Pure: compiled into Name and
    /// tests/Host.
    /// </summary>
    internal sealed class NameIdentities
    {
        private ulong _next = NameBadges.FirstMinted;

        /// <summary>A new badge for <paramref name="caller"/> to give out; <see cref="Status.MissingRights"/> for a caller that is not a delegator.</summary>
        public Status TryMint(ulong caller, out ulong badge)
        {
            badge = 0;
            if (!NameBadges.IsDelegator(caller))
                return Status.MissingRights;
            if (_next >= NameBadges.Delegator)
                return Status.QuotaExceeded;
            badge = _next++;
            return Status.Ok;
        }
    }
}
