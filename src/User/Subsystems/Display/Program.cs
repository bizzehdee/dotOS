#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// The Display subsystem (#94): serves <see cref="IDisplay"/> on the endpoint Init gave it until Init closes it. Its other grants are Device, Input and Console, each
    /// with the one role that is Display's, and its section of Config; its argument is how many pixels it has memory for.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var devices = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var input = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var console = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3));
            var settings = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 4));
            var changed = Notification.Create(out var made);
            if (made != Status.Ok || !endpoint.IsValid || !devices.IsValid || !input.IsValid || !console.IsValid || !settings.IsValid || args.Length != 1 || !ulong.TryParse(args[0], out var maxPixels))
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            var scene = new Scene(changed);
            var apps = AppSessions.Start(scene);
            if (apps == null || Thread.Start(scene.Draw) == null || !ScreenFollower.Start(devices, scene, maxPixels) || !ConsoleLink.Start(console, input, scene)
                || !LockKeeper.Start(settings, scene))
            {
                Debug.Print("no threads");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new DisplayDispatcher(new DisplayService(scene, apps)));
            Debug.Print("stopped");

            // Its other threads wait for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        private sealed class DisplayService(Scene scene, AppSessions apps) : IDisplay
        {
            public Status Size(out uint width, out uint height) => scene.TryGetSize(out width, out height) ? Status.Ok : Status.NotFound;

            public Status OpenForApp(ulong app, string name, Notification life, out Endpoint session)
            {
                session = default;
                if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.AppDisplay))
                {
                    life.Close();
                    return Status.MissingRights;
                }

                var status = apps.OpenForApp(app, name, life, out session);
                if (status == Status.Ok)
                    IpcServer.ReleaseAfterReply(session.Handle);
                return status;
            }

            public Status ExpectFileDialog(ulong app)
            {
                if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.AppDisplay))
                    return Status.MissingRights;
                scene.Enter()?.ExpectFileDialog(app);
                scene.Leave();
                return Status.Ok;
            }

            public Status AsDesktop(Notification changed)
            {
                var status = IsDesktop ? scene.Enter()?.AsDesktop(changed) ?? Status.WouldBlock : Status.MissingRights;
                if (IsDesktop)
                    scene.Leave();
                if (status != Status.Ok)
                    changed.Close();
                return status;
            }

            public Status WindowAt(uint index, out ulong window, out string app, out string title, out WindowStates states)
            {
                window = 0;
                app = title = string.Empty;
                states = WindowStates.None;
                if (!IsDesktop)
                    return Status.MissingRights;
                var status = scene.Enter()?.WindowAt(index, out window, out app, out title, out states) ?? Status.PeerDied;
                scene.Leave();
                return status;
            }

            public Status Activate(ulong window) => With(window, (desktop, number) => desktop.Activate(number));

            public Status Minimize(ulong window) => With(window, (desktop, number) => desktop.Minimize(number));

            public Status AskToClose(ulong window) => With(window, (desktop, number) => desktop.AskToClose(number));

            public Status Secure()
            {
                if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
                    return Status.MissingRights;
                scene.Secure();
                return Status.Ok;
            }

            public Status LockScreen() => With(0, (desktop, _) =>
            {
                desktop.LockScreen();
                return Status.Ok;
            });

            public Status ChangeLock() => With(0, (desktop, _) =>
            {
                desktop.ChangeLock();
                return Status.Ok;
            });

            private static bool IsDesktop => ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Desktop);

            private Status With(ulong window, Func<Desktop, ulong, Status> what)
            {
                if (!IsDesktop)
                    return Status.MissingRights;
                var desktop = scene.Enter();
                var status = desktop == null ? Status.PeerDied : what(desktop, window);
                scene.Leave();
                return status;
            }
        }
    }
}
