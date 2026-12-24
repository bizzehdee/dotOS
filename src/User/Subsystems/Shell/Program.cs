using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ShellSubsystem
{
    /// <summary>
    /// The text shell (#149). Init gives it Console (with <see cref="IConsole.ShellBadge"/>), Device as an admin, and Time, and
    /// starts it again when it ends. There are no user accounts yet, so whoever is at the console can manage drivers.
    /// </summary>
    internal static class Program
    {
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
            var ready = Notification.Create(out var created);
            if (!console.IsValid || !device.IsValid || !time.IsValid || created != Status.Ok)
            {
                Debug.Print("no console, Device or Time");
                return 1;
            }

            var terminal = new ConsoleProxy(console);
            var manager = new DeviceManagerProxy(device);
            var commands = new Commands(manager, new TimeProxy(time), line => terminal.Write(line + "\n"), session => session.Close(), name => Ejection.Run(manager, name));
            while (true)
            {
                var session = Open(terminal, ready);
                terminal.Write("DotKernel shell; type help for the commands\n" + Prompt);
                if (!Serve(terminal, commands, ready, session))
                    return 0;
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
