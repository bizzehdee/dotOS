using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.TimeSubsystem
{
    /// <summary>The Time subsystem (#56): serves <see cref="ITime"/> on the endpoint Init gave it until Init closes it. Its other grants, for the
    /// time servers (#89), are Network, to see and to reach it, and its Config section.</summary>
    internal static class Program
    {
        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            if (!endpoint.IsValid)
            {
                Debug.Print("no endpoint to serve");
                return 1;
            }

            var service = new TimeService();
            if (!FollowNetwork(service))
                Debug.Print("no time servers can be asked");
            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, new TimeDispatcher(service));
            Debug.Print("stopped");

            // The other thread waits for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        // A thread of its own: Network may start later, or not at all, and the clock is served all the same.
        private static bool FollowNetwork(TimeService service)
        {
            var network = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var settings = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var changed = Notification.Create(out var status);
            return network.IsValid && status == Status.Ok && Thread.Start(new NetworkTime(new NetworkProxy(network), endpoint => new UdpSocketProxy(endpoint),
                settings.IsValid ? new ConfigProxy(settings) : null, changed, () => Clock.MonotonicNanoseconds, Random, service.SetFromNetwork).Run) != null;
        }

        private static ulong Random()
        {
            // Without random numbers strangers could answer for a server; the kernel always has some.
            if (CurrentProcess.RandomNumber(out var value) != Status.Ok)
                CurrentProcess.Exit(1);
            return value;
        }
    }
}
