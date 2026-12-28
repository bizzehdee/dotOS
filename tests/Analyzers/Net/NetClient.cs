using DotKernel.Abi;
using DotKernel.Drivers.Net;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers.Net;

/// <summary>The stack's side of a card (#87), through the real messages. At the end no memory may be left.</summary>
internal sealed class NetClient : IDisposable
{
    private const int BatchPages = INetDevice.MaxBatchBytes / PageBuffer.PageBytes;

    private readonly int _live = PageBuffer.Live;
    private readonly NetSession _session;
    private readonly NetDeviceProxy _device;
    private readonly bool _ownsMemory;
    private int _given;

    /// <param name="ownsMemory">Nothing else has any meanwhile that <see cref="PageBuffer.Live"/> counts.</param>
    public NetClient(NetSession session, bool ownsMemory = true)
    {
        _ownsMemory = ownsMemory;
        _session = session;
        _device = new NetDeviceProxy(HostIpc.Serve(new NetDeviceDispatcher(session)));
        Assert.Equal(Status.Ok, _device.Open(Notification.Create(out _), 1, out _, out _, out _));
    }

    public bool IsUp => _device.GetLink(out var isUp, out _) == Status.Ok && isUp;

    public static byte[] Frame(int length, int seed) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 7) + seed + (i >> 8)))];

    /// <summary>Until the card has so many batches to fill.</summary>
    public void GiveMemory(int batches)
    {
        for (; _given < batches; _given++)
            Assert.Equal(Status.Ok, _device.Receive(PageBuffer.Allocate(BatchPages, out _).Detach()));
    }

    public void Send(params byte[][] frames)
    {
        var batch = NetBatch.Allocate(BatchPages, out _)!;
        Assert.All(frames, frame => Assert.True(batch.TryAdd(frame, new NetFrame(frame.Length))));
        Assert.Equal(Status.Ok, _device.Send(batch.Detach(), (uint)frames.Length));
    }

    public void SendOne(byte[] bytes, NetFrame frame)
    {
        var batch = NetBatch.Allocate(BatchPages, out _)!;
        Assert.True(batch.TryAdd(bytes, frame));
        Assert.Equal(Status.Ok, _device.Send(batch.Detach(), 1));
    }

    public byte[][] Fetch() => Fetch(out _);

    /// <summary>What arrived, and takes back what was sent.</summary>
    public byte[][] Fetch(out NetFrameFlags[] flags)
    {
        var frames = new List<byte[]>();
        var all = new List<NetFrameFlags>();
        while (_device.NextEnded(out var kind, out var count, out var memory) == Status.Ok)
        {
            var batch = NetBatch.Open(memory, count, out _)!;
            for (var i = 0; kind == NetBatchKind.Received && i < batch.Count; i++)
            {
                var into = new byte[4096];
                Assert.True(batch.TryRead(i, into, out var frame));
                frames.Add(into[..frame.Length]);
                all.Add(frame.Flags);
            }

            _given -= kind == NetBatchKind.Received ? 1 : 0;
            batch.Close();
        }

        flags = [.. all];
        return [.. frames];
    }

    public void Dispose()
    {
        _session.Stop();
        if (_ownsMemory)
            Assert.Equal(_live, PageBuffer.Live);
    }
}
