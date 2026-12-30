#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.ShellSubsystem
{
    /// <summary>What there is of the network (#88), and which apps may use it. Only to look at: <c>ping</c> is an app (#228).</summary>
    internal sealed class NetworkCommands
    {
        private const uint MaxListed = 256;

        private readonly INetwork? _network;
        private readonly INativeApi? _apps;
        private readonly PermissionCommands _permissions;
        private readonly Func<string, string, bool> _run;
        private readonly Action<string> _writeLine;

        /// <param name="network">Null in a test system, which has none.</param>
        /// <param name="apps">Null as well.</param>
        /// <param name="run">Runs an app with arguments to its end.</param>
        public NetworkCommands(INetwork? network, PermissionCommands permissions, INativeApi? apps, Func<string, string, bool> run, Action<string> writeLine)
        {
            _run = run;
            _apps = apps;
            _permissions = permissions;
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

        /// <summary><c>ping</c>, which the prompt waits for.</summary>
        public void Ping(string[] words) => _run("ping", PackageCommands.Rest(words, 1));

        private void ShowApps()
        {
            if (_apps == null)
            {
                _writeLine("this system has no apps");
                return;
            }

            var count = 0;
            foreach (var name in _permissions.Rights.Names())
            {
                var status = _apps.DeclaredBy(name, out var declared, out var listening);
                declared &= AppPermissions.Network | AppPermissions.Listen;
                if (status == Status.Ok && declared == AppPermissions.None)
                    continue;
                count++;
                var text = status == Status.Ok ? string.Empty : "its manifest cannot be read";
                for (var i = 0; i < PermissionList.Count; i++)
                {
                    if ((declared & PermissionList.At(i)) != 0)
                        text += (text.Length == 0 ? string.Empty : ", ") + PermissionList.NameAt(i) + ": " + _permissions.Rights.StateText(name, PermissionList.At(i), listening);
                }

                _writeLine(name + ": " + text);
            }

            if (count == 0)
                _writeLine("no app that runs or is installed asks for the network");
        }

        private void Block(string app, bool isBlocked)
        {
            var status = _permissions.Rights.Decide(app, AppPermissions.Network | AppPermissions.Listen, string.Empty, isBlocked ? PermissionState.Refused : PermissionState.NotDecided);
            _writeLine(status switch
            {
                Status.Ok => app + (isBlocked ? " has no network any more" : " has to ask again before it gets any of the network"),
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

        private void ShowServers(INetwork network, ServerKind kind, string what)
        {
            for (uint i = 0; i < MaxListed && network.ServerAt(kind, i, out _, out var high, out var low) == Status.Ok; i++)
                _writeLine(what + " from " + AddressText.Write(high, low));
        }

        private bool TryGet(out INetwork network)
        {
            network = _network!;
            if (_network == null)
                _writeLine("this system has no Network subsystem");
            return _network != null;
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
