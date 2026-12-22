using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Drivers.VirtioConsole;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>The virtio-console driver's port (#61) against a simulated console: both ways, a flood, and a host that takes nothing.</summary>
public sealed class VirtioConsoleTests
{
    private const int ReceiveCapacity = 8 * 512;

    [Fact]
    public void BytesGoBothWaysInOrder()
    {
        var (console, port) = Open();
        Assert.False(port.HasData);
        console.Type("hello "u8);
        console.Type("world"u8);
        Assert.Equal(Status.Ok, console.Interrupt.Wait(1));
        Assert.True(port.Service());
        var some = new byte[8];
        Assert.Equal(8, port.Read(some));
        Assert.Equal("hello wo"u8.ToArray(), some);
        Assert.Equal(3, port.Read(some));
        Assert.Equal("rld"u8.ToArray(), some[..3]);
        Assert.Equal(0, port.Read(some));

        var long_ = new byte[1300];
        new Random(2).NextBytes(long_);
        Assert.Equal(Status.Ok, port.Write(long_));
        Assert.Equal(Status.Ok, port.Write("!"u8));
        Assert.Equal([.. long_, (byte)'!'], console.Received);
    }

    /// <summary>What does not fit in the receive buffers waits at the host's end, and nothing is lost or reordered.</summary>
    [Fact]
    public void AFloodWaitsUntilTheClientReads()
    {
        var (console, port) = Open();
        var flood = new byte[ReceiveCapacity * 3 + 17];
        new Random(3).NextBytes(flood);
        console.Type(flood);
        port.Service();
        Assert.Equal(flood.Length - ReceiveCapacity, console.Waiting);

        var got = new List<byte>();
        var piece = new byte[300];
        for (var i = 0; i < 1000 && got.Count < flood.Length; i++)
        {
            port.Service();
            got.AddRange(piece[..port.Read(piece)]);
        }

        Assert.Equal(flood, got);
        Assert.Equal(0, console.Waiting);
    }

    [Fact]
    public void AHostThatTakesNothingEndsTheWrite()
    {
        var (console, port) = Open();
        console.Deaf = true;
        Assert.Equal(Status.TimedOut, port.Write("x"u8));
        console.Remove();
        Assert.Equal(Status.DeviceRemoved, port.Write("x"u8));
    }

    [Fact]
    public void ADeviceThatLiesBreaksThePort()
    {
        var (console, port) = Open();
        console.Fault = VirtioFault.TooLong;
        console.Type("x"u8);
        Assert.False(port.Service());
        Assert.True(port.IsBroken);
        Assert.Equal(0, port.Read(new byte[8]));
    }

    [Fact]
    public void NoDmaMemoryIsReported()
    {
        var console = new SimulatedConsole(new HostMemory());
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(console.Configuration, console.Bar, out var transport));
        Assert.Equal(Status.Ok, transport!.Negotiate(0, out _));
        Assert.Equal(Status.QuotaExceeded, VirtioConsolePort.Open(transport, _ => null, VirtioPciDevice.NoVector, out _));
    }

    private static (SimulatedConsole, VirtioConsolePort) Open()
    {
        var memory = new HostMemory();
        var console = new SimulatedConsole(memory);
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(console.Configuration, console.Bar, out var transport));
        Assert.Equal(Status.Ok, transport!.Negotiate(0, out _));
        Assert.Equal(Status.Ok, transport.UseMsiX(console.Interrupt.MsiAddress, console.Interrupt.MsiData));
        Assert.Equal(Status.Ok, VirtioConsolePort.Open(transport, memory.Allocate, 0, out var port));
        return (console, port!);
    }

    /// <summary>A console with one port: what a test types goes to queue 0, what the driver sends on queue 1 is kept.</summary>
    private sealed class SimulatedConsole(HostMemory memory) : SimulatedVirtioPci(memory, 3, 2, 64, 0, new byte[12])
    {
        private readonly Queue<byte> _typed = new();

        public List<byte> Received { get; } = [];

        public bool Deaf { get; set; }

        public int Waiting => _typed.Count;

        public void Type(ReadOnlySpan<byte> bytes)
        {
            foreach (var b in bytes)
                _typed.Enqueue(b);
            Poll(0);
        }

        protected override bool Serve(int queue, IReadOnlyList<SimulatedSegment> segments, out int written)
        {
            written = 0;
            var segment = Assert.Single(segments);
            Assert.Equal(queue == 0, segment.DeviceWrites);
            var bytes = Memory.At(segment.Address, segment.Length);
            if (queue == 1)
            {
                if (Deaf)
                    return false;
                Received.AddRange(bytes);
                return true;
            }

            if (_typed.Count == 0)
                return false;
            while (written < bytes.Length && _typed.Count != 0)
                bytes[written++] = _typed.Dequeue();
            return true;
        }
    }
}
