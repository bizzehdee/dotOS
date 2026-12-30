#nullable enable
using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Apps;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.ShellCommands
{
    /// <summary><c>ping &lt;name or address&gt;</c> (#88): whether a machine answers, and how soon.</summary>
    internal static class PingMachine
    {
        private const int Pings = 4;
        private const uint WaitMilliseconds = 2000;
        private const int BetweenMilliseconds = 500;
        private const ulong NanosecondsPerMillisecond = 1_000_000;
        private const ulong LookupNanoseconds = INetwork.MaxLookupMilliseconds * NanosecondsPerMillisecond;

        private const string NotAllowed = "it may not use that part of the network; see app permissions ping";

        public static bool Run(string[] words, Action<string> writeLine)
        {
            if (words.Length != 1)
            {
                writeLine("usage: ping <name or address>, such as 192.0.2.1 or 2001:db8::1");
                return false;
            }

            var status = NativeApi.Network(HostReach.Of(words[0]), out var network);
            if (status != Status.Ok || network == null)
            {
                writeLine(status == Status.MissingRights ? NotAllowed : "there is no network");
                return false;
            }

            if (!NetworkAddress.TryParse(words[0], out var address) && !Find(network, words[0], writeLine, out address))
                return false;
            // A name can be of a machine nearby, and an address that looks far away can be one.
            var reach = HostReach.Of(address.ToString());
            if ((network.Reaches & reach) == 0 && !Reopen(reach, ref network))
            {
                writeLine(NotAllowed);
                return false;
            }

            status = network.Ping(address, WaitMilliseconds, out var result, out var nanoseconds);
            foreach (var other in new[] { AppAccess.Local, AppAccess.Machine })
            {
                if (status == Status.MissingRights && (network.Reaches & other) == 0 && Reopen(other, ref network))
                    status = network.Ping(address, WaitMilliseconds, out result, out nanoseconds);
            }

            var answered = 0;
            for (var i = 1; status == Status.Ok; i++)
            {
                answered += result == PingResult.Answered ? 1 : 0;
                writeLine(result switch
                {
                    PingResult.Answered => "answer from " + address.ToString() + " after " + TimeText(nanoseconds),
                    PingResult.Unreachable => "somebody on the way says that it cannot be reached",
                    _ => "no answer in " + (WaitMilliseconds / 1000).ToString() + " s",
                });
                if (i == Pings)
                    break;
                Thread.Sleep(BetweenMilliseconds);
                status = network.Ping(address, WaitMilliseconds, out result, out nanoseconds);
            }

            writeLine(status switch
            {
                Status.Ok => answered.ToString() + " of " + Pings.ToString() + " answered",
                Status.NotFound => "there is no way to " + address.ToString(),
                Status.MissingRights => NotAllowed,
                _ => "ping failed: status " + ((ulong)status).ToString(),
            });
            return status == Status.Ok && answered != 0;
        }

        private static bool Reopen(AppAccess reach, ref NetworkAccess network)
        {
            if (NativeApi.Network(reach, out var other) != Status.Ok || other == null)
                return false;
            network.Close();
            network = other;
            return (network.Reaches & reach) != 0;
        }

        // False when it has no address, and it has said so.
        private static bool Find(NetworkAccess network, string name, Action<string> writeLine, out NetworkAddress address)
        {
            var status = network.Find(name, LookupNanoseconds, out var addresses);
            address = status == Status.Ok ? addresses[0] : default;
            writeLine(status switch
            {
                Status.Ok => name + " is " + address.ToString(),
                Status.InvalidArgument => name + " is neither a name nor an address",
                Status.NotFound => name + " has no address",
                Status.TimedOut => "no server for names has answered",
                Status.WouldBlock => "no network has named a server for names",
                Status.MissingRights => NotAllowed,
                _ => "the search for the name failed: status " + ((ulong)status).ToString(),
            });
            return status == Status.Ok;
        }

        private static string TimeText(ulong nanoseconds)
        {
            var hundredths = nanoseconds / (NanosecondsPerMillisecond / 100);
            return (hundredths / 100).ToString() + "." + (hundredths % 100).ToString("D2") + " ms";
        }
    }
}
