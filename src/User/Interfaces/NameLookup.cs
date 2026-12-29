#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary><see cref="INetwork.BeginLookup"/> for a program that has nothing else to do until it knows (#89).</summary>
    public static class NameLookup
    {
        private const ulong WaitNanoseconds = (INetwork.MaxLookupMilliseconds + 5000) * 1_000_000UL;

        /// <param name="high">With <paramref name="low"/>, the address to try first; 0 unless <paramref name="result"/> is <see cref="LookupResult.Found"/>.</param>
        /// <returns>As <see cref="INetwork.BeginLookup"/>; anything but <see cref="Status.Ok"/> says nothing about the name.</returns>
        public static Status Find(INetwork network, string name, out LookupResult result, out ulong high, out ulong low)
        {
            result = LookupResult.NoAnswer;
            high = low = 0;
            var done = Notification.Create(out var status);
            if (status != Status.Ok)
                return status;
            var theirs = done.ForSignalling(out status);
            if (status == Status.Ok)
            {
                status = network.BeginLookup(name, AddressKinds.Both, theirs, out var lookup);
                theirs.Close();
                if (status == Status.Ok)
                    status = done.Wait(WaitNanoseconds, out _);
                if (status == Status.Ok)
                {
                    status = network.EndLookup(lookup, out result, out var addresses);
                    if (status == Status.Ok && result == LookupResult.Found)
                        Read(addresses, ref result, out high, out low);
                }
            }

            done.Close();
            return status;
        }

        private static void Read(byte[] addresses, ref LookupResult result, out ulong high, out ulong low)
        {
            high = low = 0;
            if (addresses.Length < INetwork.AddressBytes)
            {
                result = LookupResult.NoAddress;
                return;
            }

            for (var i = 0; i < INetwork.AddressBytes / 2; i++)
            {
                high = (high << 8) | addresses[i];
                low = (low << 8) | addresses[(INetwork.AddressBytes / 2) + i];
            }
        }
    }
}
