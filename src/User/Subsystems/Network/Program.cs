using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.NetworkSubsystem
{
    /// <summary>
    /// The Network subsystem (#88): serves <see cref="INetwork"/> on the endpoint Init gave it until Init closes it. Its other grants are
    /// Device, with the one role that opens network cards, and its Config section.
    /// </summary>
    internal static class Program
    {
        // No call waits, so few are enough.
        private const int ServiceThreads = 2;
        private const int SocketThreads = 2;

        private static int Main()
        {
            // What Init gave it, for the least-privilege check (#59).
            Debug.Print("holds " + InitialHandles.Describe());
            var endpoint = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant));
            var devices = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 1));
            var udpEndpoint = Endpoint.Create(out var madeUdp);
            var tcpEndpoint = Endpoint.Create(out var madeTcp);
            var listenerEndpoint = Endpoint.Create(out var madeListener);
            var appEndpoint = Endpoint.Create(out var madeApp);
            var wake = Notification.Create(out var madeWake);
            if (!endpoint.IsValid || !devices.IsValid || madeUdp != Status.Ok || madeTcp != Status.Ok || madeListener != Status.Ok
                || madeApp != Status.Ok || madeWake != Status.Ok)
            {
                Debug.Print("no endpoint to serve, or no Device");
                return 1;
            }

            var secret = new byte[AddressSecret.Bytes];
            for (var i = 0; i < secret.Length; i++)
                secret[i] = (byte)Random();
            var settings = new Endpoint(InitialHandles.Get(InitialHandles.FirstGrant + 2));
            var runner = new StackRunner(wake, () => Clock.MonotonicNanoseconds, Random, secret);
            var udp = new UdpSockets(runner, udpEndpoint.ForSending);
            var tcp = new TcpSockets(runner, tcpEndpoint.ForSending);
            var listeners = new TcpListeners(runner, tcp, listenerEndpoint.ForSending);
            var lookups = new Lookups(runner);
            var pings = new Pings(runner);
            var apps = new AppSessions(runner, udp, tcp, listeners, lookups, pings, appEndpoint.ForSending);
            var service = new NetworkDispatcher(new NetworkService(runner, udp, tcp, listeners, lookups, pings, apps));
            var ok = Thread.Start(runner.Run) != null && CardFollower.Start(devices, runner, () => AddressSecret.Settle(settings.IsValid ? new ConfigProxy(settings) : null, secret));
            for (var i = 0; i < SocketThreads; i++)
            {
                ok = ok && Thread.Start(() => IpcServer.Serve(udpEndpoint, new UdpSocketDispatcher(udp))) != null
                    && Thread.Start(() => IpcServer.Serve(tcpEndpoint, new TcpSocketDispatcher(tcp))) != null;
            }

            ok = ok && Thread.Start(() => IpcServer.Serve(listenerEndpoint, new TcpListenerDispatcher(listeners))) != null
                && Thread.Start(() => IpcServer.Serve(appEndpoint, new AppNetworkDispatcher(apps))) != null;
            for (var i = 1; i < ServiceThreads; i++)
                ok = ok && Thread.Start(() => IpcServer.Serve(endpoint, service)) != null;
            if (!ok)
            {
                Debug.Print("no threads");
                return 1;
            }

            Debug.Print("serving");
            var status = IpcServer.Serve(endpoint, service);
            runner.Finish();
            Debug.Print("stopped");

            // Its other threads wait for ever, so ending Main would not end the process.
            CurrentProcess.Exit(status == Status.PeerDied || status == Status.InvalidHandle ? 0 : 1);
            return 1;
        }

        private static ulong Random()
        {
            // Without random numbers strangers could guess what belongs to a conversation; the kernel always has some.
            if (CurrentProcess.RandomNumber(out var value) != Status.Ok)
                CurrentProcess.Exit(1);
            return value;
        }
    }
}
