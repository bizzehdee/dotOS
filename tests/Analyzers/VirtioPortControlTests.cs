using System.Buffers.Binary;
using System.Text;
using DotOS.Abi;
using DotOS.Drivers;
using DotOS.Drivers.VirtioConsole;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// How the virtio-console driver learns its port and the port's name (#196), against a simulated device with control queues: a port of any number,
/// one without a name, none at all, and devices that say what makes no sense.
/// </summary>
public sealed class VirtioPortControlTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void TheNamedPortCarriesTheBytes(int number)
    {
        var (console, port, control) = Open(new SimulatedPorts(new HostMemory(), 4) { Port = number, Name = "dotos.debug"u8.ToArray() });
        Assert.Equal("dotos.debug", control!.Name);
        Assert.True(console.IsOpen);
        console.Type("hello"u8);
        Assert.True(port!.Service());
        var read = new byte[8];
        Assert.Equal(5, port.Read(read));
        Assert.Equal("hello"u8.ToArray(), read[..5]);
        Assert.Equal(Status.Ok, port.Write("back"u8));
        Assert.Equal("back"u8.ToArray(), console.Received);
    }

    [Fact]
    public void TheZeroByteThatQemuAddsIsNoPartOfTheName()
    {
        var (_, _, control) = Open(new SimulatedPorts(new HostMemory(), 2) { Port = 1, Name = "dotos.deploy\0"u8.ToArray() });
        Assert.Equal("dotos.deploy", control!.Name);
    }

    /// <summary>A name is for comparing and for the log: anything but plain characters is none, and the port works as one without.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("dotos debug")]
    [InlineData("dotos.debug\0\0")]
    [InlineData("\0")]
    [InlineData("dötos")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345")]
    public void AnyOtherNameIsNone(string name)
    {
        var (console, port, control) = Open(new SimulatedPorts(new HostMemory(), 2) { Port = 1, Name = Encoding.UTF8.GetBytes(name) });
        Assert.Equal("", control!.Name);
        console.Type("x"u8);
        Assert.True(port!.Service());
    }

    [Fact]
    public void ADeviceWithoutControlQueuesHasOnePortAndNoName()
    {
        var (console, port, control) = Open(new SimulatedPorts(new HostMemory(), 1) { Features = VirtioPciDevice.FeatureVersion1 });
        Assert.Null(control);
        console.Type("x"u8);
        Assert.True(port!.Service());
    }

    /// <summary>Only the first port is served, and nobody else's name is taken for its own.</summary>
    [Fact]
    public void AnotherPortsNameIsNotTaken()
    {
        var (_, _, control) = Open(new SimulatedPorts(new HostMemory(), 4) { Port = 1, NameFor = 2, Name = "dotos.debug"u8.ToArray() });
        Assert.Equal("", control!.Name);
    }

    [Theory]
    [InlineData(-1)]            // none
    [InlineData(2)]             // one that the device said it cannot have
    [InlineData(40_000)]
    public void NoUsablePortIsReported(int number) =>
        Assert.Equal(Status.NotFound, Find(new SimulatedPorts(new HostMemory(), 2) { Port = number }, out _));

    [Fact]
    public void AShortMessageIsLeftOut() =>
        Assert.Equal(Status.NotFound, Find(new SimulatedPorts(new HostMemory(), 2) { Port = 1, MessageBytes = 7 }, out _));

    [Fact]
    public void ADeviceThatLiesAboutLengthsIsGivenUp() =>
        Assert.Equal(Status.DeviceError, Find(new SimulatedPorts(new HostMemory(), 2) { Port = 1, Fault = VirtioFault.TooLong }, out _));

    [Fact]
    public void NoDmaMemoryIsReported()
    {
        var console = new SimulatedPorts(new HostMemory(), 2) { Port = 1 };
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(console.Configuration, console.Bar, out var transport));
        Assert.Equal(Status.QuotaExceeded, PortControl.Find(transport!, _ => null, out _));
    }

    private static Status Find(SimulatedPorts console, out PortControl? control)
    {
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(console.Configuration, console.Bar, out var transport));
        return PortControl.Find(transport!, console.Allocate, out control);
    }

    private static (SimulatedPorts, VirtioConsolePort?, PortControl?) Open(SimulatedPorts console)
    {
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(console.Configuration, console.Bar, out var transport));
        Assert.Equal(Status.Ok, PortControl.Find(transport!, console.Allocate, out var control));
        Assert.Equal(Status.Ok, VirtioConsolePort.Open(transport!, console.Allocate, VirtioPciDevice.NoVector, control, out var port));
        return (console, port, control);
    }

    /// <summary>Port 0 on queues 0 and 1, the control queues, then two for each further port.</summary>
    private sealed class SimulatedPorts(HostMemory memory, int ports) : SimulatedVirtioPci(memory, 3, 2 * ports + 2, 64, 1UL << 1, Configure(ports))
    {
        private readonly Queue<byte[]> _said = new();
        private readonly Queue<byte> _typed = new();

        public int Port { get; init; }

        public int? NameFor { get; init; }

        public byte[] Name { get; init; } = [];

        public int MessageBytes { get; init; } = 8;

        public bool IsOpen { get; private set; }

        public List<byte> Received { get; } = [];

        public DmaBuffer? Allocate(int bytes) => Memory.Allocate(bytes);

        private int Receive => Port == 0 ? 0 : 2 * Port + 2;

        public void Type(ReadOnlySpan<byte> bytes)
        {
            foreach (var b in bytes)
                _typed.Enqueue(b);
            Poll(Receive);
        }

        protected override bool Serve(int queue, IReadOnlyList<SimulatedSegment> segments, out int written)
        {
            written = 0;
            var segment = Assert.Single(segments);
            var bytes = Memory.At(segment.Address, segment.Length);
            if (queue == 3)
            {
                Hear(bytes);
                return true;
            }

            if (queue == 2)
            {
                if (!_said.TryDequeue(out var message))
                    return false;
                message.CopyTo(bytes);
                written = message.Length;
                return true;
            }

            Assert.Equal(Receive, queue & ~1);
            if (queue != Receive)
            {
                Received.AddRange(bytes);
                return true;
            }

            while (written < bytes.Length && _typed.Count != 0)
                bytes[written++] = _typed.Dequeue();
            return written != 0;
        }

        private void Hear(ReadOnlySpan<byte> message)
        {
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(message[6..]));
            switch (BinaryPrimitives.ReadUInt16LittleEndian(message[4..]))
            {
                case 0:
                    _said.Clear();
                    IsOpen = false;
                    if (Port >= 0)
                        Say(Port, 1, []);
                    break;
                case 3:
                    Assert.Equal((uint)Port, BinaryPrimitives.ReadUInt32LittleEndian(message));
                    Say(Port, 4, []);               // a console port, which is nothing to this driver
                    if (Name.Length != 0)
                        Say(NameFor ?? Port, 7, Name);
                    break;
                case 6:
                    IsOpen = true;
                    break;
            }

            Poll(2);
        }

        private void Say(int port, ushort what, byte[] rest)
        {
            var message = new byte[8 + rest.Length];
            BinaryPrimitives.WriteInt32LittleEndian(message, port);
            BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(4), what);
            rest.CopyTo(message, 8);
            _said.Enqueue(MessageBytes < 8 ? message[..MessageBytes] : message);
        }

        private static byte[] Configure(int ports)
        {
            var configuration = new byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(configuration.AsSpan(4), ports);
            return configuration;
        }
    }
}
