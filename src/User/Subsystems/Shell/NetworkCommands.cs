#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.ShellSubsystem
{
    /// <summary>What there is of the network, and whether a machine answers (#88).</summary>
    internal sealed class NetworkCommands
    {
        private const uint MaxListed = 256;
        private const int Pings = 4;
        private const uint PingMilliseconds = 2000;
        private const ulong NanosecondsPerMillisecond = 1_000_000;
        private const ulong TellNanoseconds = (PingMilliseconds + 5000) * NanosecondsPerMillisecond;
        private const ulong BetweenNanoseconds = 500 * NanosecondsPerMillisecond;

        private readonly INetwork? _network;
        private readonly INativeApi? _apps;
        private readonly Func<uint, string?> _installed;
        private readonly Action<string> _writeLine;

        /// <param name="network">Null in a test system, which has none.</param>
        /// <param name="apps">Null as well.</param>
        /// <param name="installed">The name of the installed app at an index; null past the last.</param>
        public NetworkCommands(INetwork? network, INativeApi? apps, Func<uint, string?> installed, Action<string> writeLine)
        {
            _apps = apps;
            _installed = installed;
            _network = network;
            _writeLine = writeLine;
        }

        /// <summary>What begins with <c>net</c>.</summary>
        public void Run(string[] words)
        {
            var command = words.Length == 1 ? string.Empty : words[1];
            if (command.Length == 0)
                Show();
            else if (command == "apps" && words.Length == 2)
                ShowApps();
            else if (command is "block" or "unblock" && words.Length == 3)
                Block(words[2], command == "block");
            else
                _writeLine("usage: net, net apps, net block <app> or net unblock <app>");
        }

        private void ShowApps()
        {
            if (_apps == null)
            {
                _writeLine("this system has no apps");
                return;
            }

            var names = new System.Collections.Generic.List<string>();
            for (uint i = 0; i < MaxListed && _apps.RunningApp(i, out var name) == Status.Ok; i++)
                Add(names, name);
            for (uint i = 0; i < MaxListed && _installed(i) is { } name; i++)
                Add(names, name);
            var count = 0;
            foreach (var name in names)
            {
                var status = _apps.NetworkOf(name, out var declared, out var decision);
                if (status == Status.Ok && declared.Length == 0 && decision != NetworkDecision.Blocked)
                    continue;
                count++;
                _writeLine(name + ": " + (status != Status.Ok ? "its manifest cannot be read" : (declared.Length == 0 ? "nothing" : declared) + decision switch
                {
                    NetworkDecision.Blocked => ", but it is blocked",
                    NetworkDecision.MayListen => ", which was allowed",
                    NetworkDecision.MayNotListen => ", but others were refused",
                    _ => string.Empty,
                }));
            }

            if (count == 0)
                _writeLine("no app that runs or is installed asks for the network");
        }

        private static void Add(System.Collections.Generic.List<string> names, string name)
        {
            if (!names.Contains(name))
                names.Add(name);
        }

        private void Block(string app, bool isBlocked)
        {
            var status = _apps == null ? Status.NotFound : _apps.SetNetworkBlocked(app, isBlocked);
            _writeLine(status switch
            {
                Status.Ok => app + (isBlocked ? " has no network any more" : " has what its manifest says, and has to ask again before others can connect to it"),
                Status.InvalidArgument => app + " is no name of an app",
                _ => "that could not be kept, and is forgotten when the system stops: status " + ((ulong)status).ToString(),
            });
        }

        private void Show()
        {
            if (!TryGet(out var network))
                return;
            var names = new System.Collections.Generic.Dictionary<ulong, string>();
            ulong number = 0;
            Status status;
            while ((status = network.NextInterface(number, out number, out var name, out var isUp, out var hardware, out var mtu)) == Status.Ok)
            {
                names[number] = name;
                _writeLine(name + (isUp ? " up" : " down") + (hardware == 0 ? string.Empty : ", " + HardwareText(hardware)) + ", MTU " + mtu.ToString());
                for (uint i = 0; i < MaxListed && network.AddressAt(number, i, out var high, out var low, out var prefix) == Status.Ok; i++)
                    _writeLine("  " + AddressText.Write(high, low) + "/" + prefix.ToString());
            }

            for (uint i = 0; i < MaxListed && network.RouteAt(i, out var through, out var high, out var low, out var prefix, out var gatewayHigh, out var gatewayLow) == Status.Ok; i++)
            {
                // The address 0 of either kind says that it is on the cable itself.
                if (gatewayHigh == 0 && (uint)gatewayLow == 0)
                    continue;
                var to = prefix == 0 ? "everything else" : AddressText.Write(high, low) + "/" + prefix.ToString();
                _writeLine(to + (prefix != 0 ? string.Empty : AddressText.IsV4(gatewayHigh, gatewayLow) ? " of IPv4" : " of IPv6")
                    + " through " + AddressText.Write(gatewayHigh, gatewayLow) + (names.TryGetValue(through, out var name) ? " on " + name : string.Empty));
            }

            ShowServers(network, ServerKind.Names, "names");
            ShowServers(network, ServerKind.Time, "the time");
            if (status != Status.NotFound)
                _writeLine("net failed: status " + ((ulong)status).ToString());
        }

        /// <summary><c>ping</c>.</summary>
        public void Ping(string[] words)
        {
            if (words.Length != 2)
            {
                _writeLine("usage: ping <name or address>, such as 192.0.2.1 or 2001:db8::1");
                return;
            }

            if (!TryGet(out var network))
                return;
            if (!AddressText.TryRead(words[1], out var high, out var low) && !Find(network, words[1], out high, out low))
                return;
            var done = Notification.Create(out var status);
            var answered = 0;
            for (var i = 0; i < Pings && status == Status.Ok; i++)
            {
                if (i != 0)
                    done.Wait(BetweenNanoseconds, out _);
                status = Ask(network, high, low, done, out var result, out var nanoseconds);
                if (status != Status.Ok)
                    break;
                answered += result == PingResult.Answered ? 1 : 0;
                _writeLine(result switch
                {
                    PingResult.Answered => "answer from " + AddressText.Write(high, low) + " after " + TimeText(nanoseconds),
                    PingResult.Unreachable => "somebody on the way says that it cannot be reached",
                    _ => "no answer in " + (PingMilliseconds / 1000).ToString() + " s",
                });
            }

            if (done.IsValid)
                done.Close();
            if (status == Status.NotFound)
                _writeLine("there is no way to " + AddressText.Write(high, low));
            else if (status != Status.Ok)
                _writeLine("ping failed: status " + ((ulong)status).ToString());
            else
                _writeLine(answered.ToString() + " of " + Pings.ToString() + " answered");
        }

        private void ShowServers(INetwork network, ServerKind kind, string what)
        {
            for (uint i = 0; i < MaxListed && network.ServerAt(kind, i, out _, out var high, out var low) == Status.Ok; i++)
                _writeLine(what + " from " + AddressText.Write(high, low));
        }

        // False when it has no address, and it has said so.
        private bool Find(INetwork network, string name, out ulong high, out ulong low)
        {
            var status = NameLookup.Find(network, name, out var result, out high, out low);
            var isFound = status == Status.Ok && result == LookupResult.Found;
            if (isFound)
                _writeLine(name + " is " + AddressText.Write(high, low));
            else if (status == Status.InvalidArgument)
                _writeLine(name + " is neither a name nor an address");
            else if (status != Status.Ok)
                _writeLine("the search for the name failed: status " + ((ulong)status).ToString());
            else
                _writeLine(result switch
                {
                    LookupResult.NoServer => "no network has named a server for names",
                    LookupResult.NoAnswer => "no server for names has answered",
                    _ => name + " has no address",
                });
            return isFound;
        }

        private static Status Ask(INetwork network, ulong high, ulong low, Notification done, out PingResult result, out ulong nanoseconds)
        {
            result = PingResult.TimedOut;
            nanoseconds = 0;
            var theirs = done.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            status = network.BeginPing(high, low, PingMilliseconds, theirs, out var ping);
            theirs.Close();
            while (status == Status.Ok)
            {
                status = network.EndPing(ping, out result, out nanoseconds);
                if (status != Status.WouldBlock)
                    break;
                // Network says it in time; if it does not, it is gone.
                status = done.Wait(TellNanoseconds, out _);
            }

            return status;
        }

        private bool TryGet(out INetwork network)
        {
            network = _network!;
            if (_network == null)
                _writeLine("this system has no Network subsystem");
            return _network != null;
        }

        private static string TimeText(ulong nanoseconds)
        {
            var hundredths = nanoseconds / (NanosecondsPerMillisecond / 100);
            return (hundredths / 100).ToString() + "." + (hundredths % 100).ToString("D2") + " ms";
        }

        // The first byte is in the lowest.
        private static string HardwareText(ulong address)
        {
            var text = string.Empty;
            for (var i = 0; i < 6; i++)
                text += (i == 0 ? string.Empty : ":") + ((address >> (8 * i)) & 0xFF).ToString("x2");
            return text;
        }
    }
}
