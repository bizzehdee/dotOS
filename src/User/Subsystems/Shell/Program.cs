using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.ShellSubsystem
{
    /// <summary>
    /// The text shell (#149). Init gives it Console (with <see cref="IConsole.ShellBadge"/>), Device as an admin, Time, FileSystem to
    /// read (#78), Package as an admin, ApiNative to start apps, Power as an admin (#79), Network to see what there is (#88) and Permissions for the owner's word (#213), and starts it again when it ends. There are no user accounts yet, so whoever is at the console can manage drivers and apps, and turn the machine off.
    /// </summary>
    internal static class Program
    {
        private const int PermissionsHandle = InitialHandles.FirstGrant + 8;
        private const int ProcessesHandle = InitialHandles.FirstGrant + 9;
        private const string Prompt = "dk> ";

        // A restarted Console has forgotten the session and signals nothing, so the shell looks this often.
        private const ulong SessionCheckNanoseconds = 1_000_000_000;
        private const ulong RetryMilliseconds = 100;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var console = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var device = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var time = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var files = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3));
            var packages = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 4));
            var api = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 5));
            var power = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 6));       // none in a test system
            var network = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 7));     // nor this
            var ready = Notification.Create(out var created);
            if (!console.IsValid || !device.IsValid || !time.IsValid || !files.IsValid || !packages.IsValid || !api.IsValid || created != Status.Ok)
            {
                Debug.Print("something that it needs is missing");
                return 1;
            }

            var terminal = new ConsoleProxy(console);
            var manager = new DeviceManagerProxy(device);
            Action<string> writeLine = line => terminal.Write(line + "\n");
            var top = new OpenedDirectory(files);
            var apps = new NativeApiProxy(api);
            var installed = new PackagesProxy(packages);
            FileOpener open = (string path, out Endpoint file) =>
            {
                var status = top.OpenFile(path, FileRights.Read, FileCreation.Never, out var opened);
                file = status == Status.Ok ? opened.Session : default;
                return status;
            };
            Action<Endpoint> close = file => new OpenedDirectory(file).Close();
            var fetching = new Repositories(installed, new TimeProxy(time), arguments => AppRunner.Run(apps, FileCommands.Fetcher, arguments, writeLine), FileCommands.Fetched, open, close,
                path => top.Remove(path), writeLine);
            var repositories = new RepositoryCommands(installed, fetching, writeLine);
            var packageCommands = new PackageCommands(installed, open, close, (name, arguments) => AppRunner.Start(apps, name, arguments, writeLine), repositories, writeLine);
            var permissions = new PermissionCommands(new AppRights(new PermissionsProxy(new Endpoint(InitialHandles.Get(PermissionsHandle))), apps,
                index => installed.At(index, out var name, out _, out _) == Status.Ok ? name : null), writeLine);
            Func<string, string, bool> run = (name, arguments) => AppRunner.Run(apps, name, arguments, writeLine);
            var stop = power.IsValid ? new PowerProxy(power) : null;
            var commands = new Commands(manager, new TimeProxy(time), writeLine, session => session.Close(), name => Ejection.Run(manager, name), packageCommands, new TrustCommands(installed, open, close, writeLine),
                new FileCommands(top, run, (name, text, names) => AppRunner.RunCommand(apps, name, text, names, writeLine), writeLine),
                new NetworkCommands(network.IsValid ? new NetworkProxy(network) : null, permissions, apps, run, writeLine), permissions,
                new MemoryCommand(new ProcessServiceProxy(new Endpoint(InitialHandles.Get(ProcessesHandle))), writeLine),
                stop, new CpuCommand(stop, writeLine, () => Thread.Sleep(50)), new SuspendCommand(stop, writeLine, () => Thread.Sleep(50)));
            while (true)
            {
                var session = Open(terminal, ready);
                terminal.Write("dotOS shell; type help for the commands\n" + Prompt);
                // Not by returning: a thread waits for each app that runs, and the process would go on without a shell (#185).
                if (!Serve(terminal, commands, ready, session))
                    CurrentProcess.Exit(0);
            }
        }

        // A session, asking until Console gives one: it may be down for a moment.
        private static ulong Open(ConsoleProxy terminal, Notification ready)
        {
            while (true)
            {
                var signaller = ready.ForSignalling(out var made);
                if (made == Status.Ok && terminal.Open(signaller, out var session) == Status.Ok)
                    return session;
                Thread.Sleep(RetryMilliseconds);
            }
        }

        // Runs each typed line until Console no longer knows the session (true) or a command ends the shell (false).
        private static bool Serve(ConsoleProxy terminal, Commands commands, Notification ready, ulong session)
        {
            while (true)
            {
                Status status;
                while ((status = terminal.Read(session, out var line)) == Status.Ok)
                {
                    if (!commands.Run(line))
                        return false;
                    terminal.Write(Prompt);
                }

                if (status != Status.WouldBlock)
                    return true;
                ready.Wait(SessionCheckNanoseconds, out _);
            }
        }
    }
}
