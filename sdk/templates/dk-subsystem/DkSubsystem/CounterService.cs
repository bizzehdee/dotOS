using DotKernel.Abi;
using DotKernel.Ipc;

namespace DkSubsystem
{
    /// <summary>
    /// The service. A caller is known by its capability's badge, which whoever gave it the capability chose and it cannot
    /// change, never by anything it says about itself. Calls come one at a time, from IpcServer.Serve.
    /// </summary>
    public sealed class CounterService : ICounter
    {
        /// <summary>A service holds no more for its clients than it has decided to.</summary>
        public const int MaxClients = 64;

        private readonly ulong[] _badges = new ulong[MaxClients];
        private readonly ulong[] _totals = new ulong[MaxClients];
        private int _count;

        public Status Add(uint amount, out ulong total)
        {
            total = 0;
            var badge = IpcServer.CallerBadge;
            if (badge == 0)
                return Status.MissingRights;
            var at = 0;
            while (at < _count && _badges[at] != badge)
                at++;
            if (at == MaxClients)
                return Status.QuotaExceeded;
            if (at == _count)
                _badges[_count++] = badge;
            _totals[at] += amount;
            total = _totals[at];
            return Status.Ok;
        }
    }
}
