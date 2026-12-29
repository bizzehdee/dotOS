#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.DisplaySubsystem
{
    /// <summary>
    /// The Display subsystem (#94): serves <see cref="IDisplay"/> on the endpoint Init gave it until Init closes it. Its other grants are Device, Input and Console, each
    /// with the one role that is Display's; its argument is how many pixels it has memory for.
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
            var changed = Notification.Create(out var made);
            if (made != Status.Ok || !endpoint.IsValid || !devices.IsValid || !input.IsValid || !console.IsValid || args.Length != 1 || !ulong.TryParse(args[0], out var maxPixels))
            {
                Debug.Print("something that Init gives is missing");
                return 1;
            }

            var scene = new Scene(changed);
            var apps = AppSessions.Start(scene);
            if (apps == null || Thread.Start(scene.Draw) == null || !ScreenFollower.Start(devices, scene, maxPixels) || !ConsoleLink.Start(console, input, scene))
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
        }
    }
}
