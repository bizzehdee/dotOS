#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.PermissionsSubsystem
{
    /// <summary>
    /// The Permissions subsystem (#213): serves <see cref="IPermissions"/> on the endpoint Init gave it. After that Init gives it Config with the permission delegator's bit,
    /// Console with the prompt role, Time, and a Log writer with the audit flag.
    /// </summary>
    internal static class Program
    {
        private const ulong NanosecondsPerDay = 86_400_000_000_000;
        private const ulong DiskNanoseconds = 10_000_000_000;

        private static int Main()
        {
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var config = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var prompt = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var clock = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 3));
            var writer = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 4));
            var changed = Notification.Create(out var status);
            if (!endpoint.IsValid || !config.IsValid || !prompt.IsValid || !clock.IsValid || !writer.IsValid || status != Status.Ok)
            {
                Debug.Print("something that it needs is missing");
                return 1;
            }

            var time = new TimeProxy(clock);
            var log = new LogProxy(writer);
            var service = new PermissionService(new DecisionFile(new ConfigProxy(config), changed), new ConsoleProxy(prompt),
                () => time.UtcNow(out var now) == Status.Ok ? (uint)(now / NanosecondsPerDay) : 0,
                () => Clock.MonotonicNanoseconds < DiskNanoseconds, work => Thread.Start(work) != null, text => log.Audit(text));
            Thread.Start(() =>
            {
                while (changed.Wait(out _) == Status.Ok)
                    service.Tell();
            });
            Debug.Print("serving");
            status = IpcServer.Serve(endpoint, new PermissionsDispatcher(service));
            Debug.Print("stopped");
            // Whatever a question waits for.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }
    }
}
