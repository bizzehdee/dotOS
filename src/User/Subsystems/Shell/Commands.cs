#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;
using DotOS.Ipc;

namespace DotOS.ShellSubsystem
{
    /// <summary>
    /// The shell's commands (#149): each takes the words typed and writes lines. Device does what <c>drv</c> asks on its own
    /// thread after the call returns, so the shell says what was asked for, not that it is done. Tested on the host.
    /// </summary>
    internal sealed class Commands
    {
        // A walk of Device's lists ends here even if they grow while it runs.
        private const uint MaxListed = 1024;

        private readonly IDeviceManager _device;
        private readonly ITime _time;
        private readonly Action<string> _writeLine;
        private readonly Action<Endpoint> _close;
        private readonly Func<string, Status> _eject;
        private readonly PackageCommands _packages;
        private readonly TrustCommands _trust;
        private readonly FileCommands _files;
        private readonly NetworkCommands _network;
        private readonly PermissionCommands _permissions;
        private readonly MemoryCommand _memory;
        private readonly IPower? _power;
        private readonly CpuCommand _cpus;
        private readonly SuspendCommand _suspend;

        /// <param name="power">The Power subsystem; null in a test system, which has none.</param>
        /// <param name="close">Ends a session with a device.</param>
        /// <param name="eject">Has Device eject the device of that name, and waits for the end (<see cref="Ejection"/>).</param>
        public Commands(IDeviceManager device, ITime time, Action<string> writeLine, Action<Endpoint> close, Func<string, Status> eject, PackageCommands packages, TrustCommands trust, FileCommands files, NetworkCommands network, PermissionCommands permissions, MemoryCommand memory, IPower? power, CpuCommand cpus,
            SuspendCommand suspend)
        {
            _memory = memory;
            _network = network;
            _permissions = permissions;
            _files = files;
            _packages = packages;
            _trust = trust;
            _power = power;
            _cpus = cpus;
            _suspend = suspend;
            _eject = eject;
            _close = close;
            _device = device;
            _time = time;
            _writeLine = writeLine;
        }

        /// <summary>Runs one typed line; false when it asks the shell to end.</summary>
        public bool Run(string line)
        {
            if (_packages.Answer(line) || _files.Run(line))
                return true;
            var words = Words(line);
            if (words.Length == 0)
                return true;
            switch (words[0])
            {
                case "exit":
                    return false;
                case "help":
                    Help();
                    break;
                case "devices":
                    Devices();
                    break;
                case "power":
                    Power(words);
                    break;
                case "time":
                    Time();
                    break;
                case "drv":
                    Driver(words);
                    break;
                case "memory":
                    _memory.Run();
                    break;
                case "app":
                    _permissions.Run(words);
                    break;
                case "net":
                    _network.Run(words);
                    break;
                case "cpu":
                    _cpus.Run(words);
                    break;
                case "gpio":
                    Gpio(words);
                    break;
                case "ping":
                    _network.Ping(words);
                    break;
                case "shutdown":
                    Stop(PowerRequest.TurnOff);
                    break;
                case "restart":
                    Stop(PowerRequest.Restart);
                    break;
                case "pkg":
                    _packages.Run(words);
                    break;
                case "trust":
                    _trust.Run(words);
                    break;
                case "run":
                    _packages.Start(words);
                    break;
                default:
                    _packages.StartNamed(words);
                    break;
            }

            return true;
        }

        private static string[] Words(string line)
        {
            var words = new List<string>();
            var start = -1;
            for (var i = 0; i <= line.Length; i++)
            {
                var space = i == line.Length || line[i] == ' ' || line[i] == '\t';
                if (!space && start < 0)
                    start = i;
                if (space && start >= 0)
                {
                    words.Add(line.Substring(start, i - start));
                    start = -1;
                }
            }

            return words.ToArray();
        }

        private void Help()
        {
            _writeLine("devices               the device tree, with each node's driver");
            _writeLine("power                 batteries, adapters, buttons, lids and temperatures");
            _writeLine("power profile [name]  balanced, performance or saver");
            _writeLine("power suspend  suspend the machine to memory");
            _writeLine("time                  the date and time");
            _writeLine("memory                what each program uses, and what is left for more");
            _writeLine("cpu                   the CPUs, and which are on");
            _writeLine("cpu off|on <number>   stop one, and start it again");
            _writeLine("gpio                  the pins on the board's header, and what they do");
            _writeLine("gpio <pin> high|low   drive one");
            _writeLine("gpio <pin> in [up|down] stop that, and pull it up or down");
            _writeLine("app permissions [<app>]  what apps may do");
            _writeLine("app allow|deny|forget <app> <permission>  change that; forget has the app ask again");
            _writeLine("net                   the network interfaces, their addresses, and the ways out");
            _writeLine("net apps              which apps may use the network, and how");
            _writeLine("net block <app>       take the network from an app, now and for good");
            _writeLine("net unblock <app>     give it back");
            _writeLine("ping <name>           whether a machine answers, by its name or address, and how soon");
            _writeLine("drv list              the drivers, and which run");
            _writeLine("drv load <driver>     start a driver");
            _writeLine("drv unload <driver>   remove its devices and stop it");
            _writeLine("drv reload <driver>   unload and load it, with the same devices, as it now is on the disk");
            _writeLine("drv install <file>    install a driver from a .dkpkg file; one that runs changes with drv reload");
            _writeLine("drv kill <driver>     end it as a crash would; Device restarts it");
            _writeLine("drv eject <device>    make a device safe to take out, by its name in devices");
            _writeLine("pkg list              the installed apps");
            _writeLine("pkg install <file>    install or update an app from a .dkpkg file, such as /Volumes/<disk>/<name>.dkpkg");
            _writeLine("pkg install <name>    install an app or a driver from a repository");
            _writeLine("pkg available         what the repositories have");
            _writeLine("pkg update            install what is newer in the repositories");
            _writeLine("pkg repo list         the repositories");
            _writeLine("pkg repo add <address> take packages from one, such as https://example.org/packages/");
            _writeLine("pkg repo remove <address> take none from it any more");
            _writeLine("pkg rollback <app>    go back to the version before");
            _writeLine("pkg system            the installed system, and the one before it; a new one comes with pkg install");
            _writeLine("pkg system rollback   start the system before again");
            _writeLine("pkg uninstall <app>   remove an app; asks about its data");
            _writeLine("trust list            whose certificates apps believe when they connect to a server");
            _writeLine("trust add <file>      believe one more, by its certificate");
            _writeLine("trust remove <number> believe one no more, by the start of its number in the list");
            _writeLine("trust restore <number> take that back");
            _writeLine("<app> [arguments]     start an app");
            _writeLine("run <app> [arguments] the same, also for one that is called like a command");
            _writeLine("fetch <address>       show what is at an address of the web, such as https://example.org/file");
            _writeLine("fetch <address> <file> put it into a file");
            _writeLine("ls [directory]        what is in it; / without one, and other disks are in /Volumes");
            _writeLine("cat <file>            show a file as text");
            _writeLine("cp <file> <to>        copy a file, to a new name or into a directory");
            _writeLine("mv <name> <to>        move or rename; between disks only a file");
            _writeLine("rm <name>             remove a file or an empty directory");
            _writeLine("mkdir <directory>     make a directory");
            _writeLine("append <file> <text>  add a line to a file, which is made when it is missing");
            _writeLine("shutdown              end everything in order and turn the machine off");
            _writeLine("restart               the same, and start it again");
            _writeLine("exit                  end this shell; a new one starts");
        }

        private void Stop(PowerRequest request)
        {
            var status = _power?.Request(request) ?? Status.NotFound;
            _writeLine(status switch
            {
                Status.Ok => request == PowerRequest.Restart ? "restarting; everything is ended in order first" : "shutting down; everything is ended in order first",
                Status.AlreadyExists => "the machine is stopping already",
                Status.NotFound => "this system has no Power subsystem",
                _ => "failed: status " + ((ulong)status).ToString(),
            });
        }

        private void Devices()
        {
            if (!TryNodes("devices", out var nodes))
                return;
            var lines = DeviceTree.Lines(nodes);
            for (var i = 0; i < lines.Length; i++)
                _writeLine(lines[i]);
        }

        // What the drivers of such devices publish (#67).
        private void Power(string[] words)
        {
            if (words.Length > 1)
            {
                if (words.Length <= 3 && words[1] == "profile")
                    Profile(words.Length == 3 ? words[2] : null);
                else if (words.Length == 2 && words[1] == "suspend")
                    _suspend.Run();
                else
                    _writeLine("power, or power profile [name], or power suspend");
                return;
            }

            if (!TryNodes("power", out var nodes))
                return;
            var isAny = false;
            foreach (var node in nodes)
            {
                var report = node.Name.Length == 0 ? null : PowerReport.For(node.Driver);
                // One that has gone since is passed over.
                if (report == null || _device.OpenSession(node.Name, out var session) != Status.Ok)
                    continue;
                _writeLine(node.Name + ": " + report(session));
                _close(session);
                isAny = true;
            }

            if (!isAny)
                _writeLine("the firmware describes no battery, adapter, button, lid or thermal zone");
        }

        private void Gpio(string[] words)
        {
            if (!TryNodes("gpio", out var nodes))
                return;
            foreach (var node in nodes)
            {
                if (node.Driver != "bcm-gpio" || node.Name.Length == 0 || _device.OpenSession(node.Name, out var session) != Status.Ok)
                    continue;
                new GpioCommand(new GpioProxy(session), _writeLine).Run(words);
                _close(session);
                return;
            }

            _writeLine("this machine has no header with pins");
        }

        // How the CPUs weigh speed against energy (#102).
        private void Profile(string? name)
        {
            var profile = PowerProfile.Balanced;
            if (name != null && !PowerProfiles.TryFind(name, out profile))
            {
                _writeLine("the power profiles are balanced, performance and saver");
                return;
            }

            var status = _power == null ? Status.PeerDied : name == null ? _power.GetProfile(out profile) : _power.SetProfile(profile);
            _writeLine(_power == null ? "this system has no Power subsystem"
                : status == Status.Ok ? "power profile: " + PowerProfiles.NameOf(profile)
                : "failed: status " + ((ulong)status).ToString());
        }

        private bool TryNodes(string command, out List<DeviceNode> nodes)
        {
            nodes = new List<DeviceNode>();
            var status = Status.Ok;
            for (uint i = 0; i < MaxListed; i++)
            {
                status = _device.NodeAt(i, out var id, out var parent, out var matchKey, out var driver, out var name);
                if (status != Status.Ok)
                    break;
                nodes.Add(new DeviceNode(id, parent, matchKey, driver, name));
            }

            if (status == Status.Ok || status == Status.NotFound)
                return true;
            Failed(command, status);
            return false;
        }

        private void Time()
        {
            var status = _time.UtcNow(out var now);
            if (status == Status.WouldBlock)
                _writeLine("no clock has set the time yet");
            else if (status != Status.Ok)
                Failed("time", status);
            else
                _writeLine(UtcText.Format(now) + (_time.Source(out var source) != Status.Ok ? string.Empty : source switch
                {
                    UtcSource.Seed => " (from the boot loader)",
                    UtcSource.Network => " (from the network)",
                    _ => " (from the machine's clock)",
                }));
        }

        private void Driver(string[] words)
        {
            if (words.Length == 2 && words[1] == "list")
            {
                Drivers();
                return;
            }

            if (words.Length >= 3 && words[1] == "install")
            {
                _packages.Install(PackageCommands.Rest(words));
                return;
            }

            if (words.Length != 3)
            {
                _writeLine("usage: drv list | drv install <file> | drv load|unload|reload|kill <driver> | drv eject <device>");
                return;
            }

            var driver = words[2];
            if (words[1] == "eject")
            {
                Eject(driver);
                return;
            }

            Status status;
            switch (words[1])
            {
                case "load":
                    status = _device.Load(driver);
                    break;
                case "unload":
                    status = _device.Unload(driver);
                    break;
                case "reload":
                    status = _device.Reload(driver);
                    break;
                case "kill":
                    status = _device.Kill(driver);
                    if (status == Status.InvalidArgument)
                    {
                        _writeLine(driver + " is not running");
                        return;
                    }

                    break;
                default:
                    _writeLine("drv " + words[1] + ": no such command; try help");
                    return;
            }

            if (status == Status.NotFound)
                _writeLine("no driver is called " + driver);
            else if (status != Status.Ok)
                Failed("drv " + words[1], status);
            else
                _writeLine("asked Device to " + words[1] + " " + driver);
        }

        // Unlike the others this waits: the answer is what somebody needs before they pull it out.
        private void Eject(string device)
        {
            var status = _eject(device);
            _writeLine(status switch
            {
                Status.Ok => device + " can be taken out now",
                Status.NotFound => "no device is called " + device,
                Status.NotImplemented => device + " cannot be taken out while the system runs",
                Status.WouldBlock => device + " is still in use and stays; what was written to it may not be on it",
                _ => "drv eject failed: status " + ((ulong)status).ToString(),
            });
        }

        private void Drivers()
        {
            for (uint i = 0; i < MaxListed; i++)
            {
                var status = _device.List(i, out var driver, out var version, out var running, out var devices);
                if (status == Status.NotFound)
                    return;
                if (status != Status.Ok)
                {
                    Failed("drv list", status);
                    return;
                }

                _writeLine(driver + " " + version + (running ? " running, devices: " + devices.ToString() : " stopped"));
            }
        }

        private void Failed(string command, Status status) => _writeLine(command + " failed: status " + ((ulong)status).ToString());
    }
}
