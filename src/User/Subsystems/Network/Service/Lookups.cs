#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>The searches for names that callers began (#89), known by the caller's badge.</summary>
    internal sealed class Lookups
    {
        public const int MostOfOneApp = 4;

        private readonly StackRunner _runner;
        private readonly CallersRequests<Lookup> _requests;

        public Lookups(StackRunner runner)
        {
            _runner = runner;
            _requests = new CallersRequests<Lookup>(runner.Stack.Resolver.End);
        }

        /// <param name="done">This one's from now on.</param>
        /// <param name="most">How many the caller may have at once.</param>
        public Status Begin(string? name, AddressKinds kinds, Notification done, int most, out ulong lookup)
        {
            lookup = 0;
            var status = Status.QuotaExceeded;
            _runner.Enter();
            var begun = _requests.CountOfCaller() >= most ? null : _runner.Stack.Resolver.Begin(name ?? string.Empty, kinds, out status);
            if (begun != null)
            {
                lookup = _requests.Add(begun, done);
                // It may be known already, and then nothing wakes the thread.
                _requests.Sweep(_runner.Now);
            }

            _runner.Leave();
            if (begun == null)
                done.Close();
            return status;
        }

        public Status End(ulong lookup, out LookupResult result, out byte[] addresses)
        {
            result = LookupResult.NoAnswer;
            addresses = Array.Empty<byte>();
            _runner.Enter();
            var status = _requests.TryTake(lookup, out var ended);
            _runner.Leave();
            if (ended == null)
                return status;
            result = ended.Result;
            addresses = new byte[ended.Addresses.Count * INetwork.AddressBytes];
            for (var i = 0; i < ended.Addresses.Count; i++)
                ended.Addresses[i].WriteV6(addresses.AsSpan(i * INetwork.AddressBytes));
            return status;
        }

        /// <summary>With the lock held.</summary>
        public void Sweep(ulong now) => _requests.Sweep(now);
    }
}
