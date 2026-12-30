using DotOS.Abi;
using DotOS.Drivers.Net;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.NetworkSubsystem;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Network;

/// <summary>What the Network subsystem does for others (#88), through the real messages, on a card whose driver is the test.</summary>
internal sealed class ServiceBench
{
    public const ulong Second = StackBench.Second;

    private readonly StackRunner _runner;
    private readonly byte[] _frame = new byte[INetDevice.MaxBatchBytes];

    public ServiceBench(NetOffloads offloads = NetOffloads.None)
    {
        var random = new Random(1);
        _runner = new StackRunner(Notification.Create(out _), () => Now, () => (ulong)random.NextInt64(), StackBench.Secret);
        var endpoints = new Endpoint[4];
        MintCapability Mint(int which) => (ulong badge, out Status status) =>
        {
            status = Status.Ok;
            return HostIpc.WithBadge(endpoints[which], badge);
        };
        var udp = new UdpSockets(_runner, Mint(0));
        var tcp = new TcpSockets(_runner, Mint(1));
        var listeners = new TcpListeners(_runner, tcp, Mint(2));
        endpoints[0] = HostIpc.Serve(new UdpSocketDispatcher(udp));
        endpoints[1] = HostIpc.Serve(new TcpSocketDispatcher(tcp));
        endpoints[2] = HostIpc.Serve(new TcpListenerDispatcher(listeners));
        var lookups = new Lookups(_runner);
        var pings = new Pings(_runner);
        var apps = new AppSessions(_runner, udp, tcp, listeners, lookups, pings, Mint(3));
        endpoints[3] = HostIpc.Serve(new AppNetworkDispatcher(apps));
        Service = HostIpc.Serve(new NetworkDispatcher(new NetworkService(_runner, udp, tcp, listeners, lookups, pings, apps)));
        Driver = new NetSession(StackBench.OwnCard, 1500, offloads, () => { });
        Driver.SetLink(true, 0);
    }

    public ulong Now { get; private set; } = 5 * Second;

    public NetSession Driver { get; }

    /// <summary>The driver has no room for batches.</summary>
    public bool Refuses { get; set; }

    private Endpoint Service { get; }

    public NetworkProxy As(ulong badge) => new(HostIpc.WithBadge(Service, badge));

    public NetworkProxy User(ulong which = 0) => As(ServiceRoles.Network | which);

    public bool Add(ulong publication = 1) => _runner.AddCard("card.0", publication, HostIpc.Serve(new NetDeviceDispatcher(new ShortOfMemory(this))));

    public void Remove() => _runner.RemoveCards(_ => true);

    /// <summary>A card with an address that needs no server.</summary>
    public void AddWithAddress()
    {
        Assert.True(Add());
        Work();
        _runner.Enter();
        var card = _runner.Stack.Interfaces[^1];
        Assert.True(_runner.Stack.SetAddress4(card, StackBench.Ip(StackBench.Own), 24, StackBench.Ip(StackBench.Gateway)));
        _runner.Leave();
        Sent();
    }

    public ulong Work(ulong later = 0)
    {
        Now += later;
        return _runner.Work();
    }

    public void Arrive(params byte[][] frames)
    {
        foreach (var frame in frames)
            Driver.Received(frame);
        Driver.EndReceiving();
        Work();
    }

    /// <summary>The next of what the driver was given to send, with what the card is to do to it.</summary>
    public byte[]? NextSent(out NetFrame frame) => Driver.TryTake(_frame, out frame) ? _frame[..frame.Length] : null;

    /// <summary>What the driver was given to send.</summary>
    public byte[][] Sent()
    {
        var frames = new List<byte[]>();
        while (Driver.TryTake(_frame, out var frame))
            frames.Add(_frame[..frame.Length]);
        return [.. frames];
    }

    private sealed class ShortOfMemory(ServiceBench bench) : INetDevice
    {
        public Status Open(Notification changed, ulong bits, out ulong address, out uint mtu, out NetOffloads offloads) =>
            bench.Driver.Open(changed, bits, out address, out mtu, out offloads);

        public Status GetLink(out bool isUp, out ulong bitsPerSecond) => bench.Driver.GetLink(out isUp, out bitsPerSecond);

        public Status Send(MemoryObject batch, uint frames) => bench.Refuses ? Refuse(batch) : bench.Driver.Send(batch, frames);

        public Status Receive(MemoryObject batch) => bench.Refuses ? Refuse(batch) : bench.Driver.Receive(batch);

        public Status NextEnded(out NetBatchKind kind, out uint frames, out MemoryObject batch) => bench.Driver.NextEnded(out kind, out frames, out batch);

        private static Status Refuse(MemoryObject batch)
        {
            batch.Close();
            return Status.QuotaExceeded;
        }
    }
}
