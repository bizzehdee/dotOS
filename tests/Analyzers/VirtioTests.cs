using System.Buffers.Binary;
using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// The SDK's virtqueue and virtio-pci transport against a simulated virtio disk (#61, plan §16: "simulated virtio"): a read,
/// write and flush round trip, more requests than the ring's length, out-of-order use, and devices that break the rules.
/// </summary>
public sealed class VirtioTests
{
    private const int Sectors = 16;
    private const int QueueSize = 8;

    [Fact]
    public void ADriverReadsWritesAndFlushesTheDisk()
    {
        var disk = new Disk();
        Assert.Equal((ulong)Sectors, disk.Capacity);
        Assert.Equal(VirtioStatus.Acknowledge | VirtioStatus.Driver | VirtioStatus.FeaturesOk | VirtioStatus.DriverOk, disk.Device.State);

        var data = new byte[1024];
        new Random(1).NextBytes(data);
        Assert.Equal(SimulatedVirtioBlk.StatusOk, disk.Request(SimulatedVirtioBlk.TypeOut, 3, data));
        Assert.Equal(data, disk.Device.Data[(3 * 512)..(5 * 512)]);
        Assert.All(disk.Device.Durable, b => Assert.Equal(0, b));
        Assert.Equal(SimulatedVirtioBlk.StatusOk, disk.Request(SimulatedVirtioBlk.TypeFlush, 0, []));
        Assert.Equal(disk.Device.Data, disk.Device.Durable);

        var back = new byte[1024];
        Assert.Equal(SimulatedVirtioBlk.StatusOk, disk.Request(SimulatedVirtioBlk.TypeIn, 3, back));
        Assert.Equal(data, back);
        Assert.Equal(Status.Ok, disk.Device.Interrupt.Wait(1));
        Assert.Equal(Status.TimedOut, disk.Device.Interrupt.Wait(1));
    }

    [Fact]
    public void TheDevicesOwnErrorsComeBackAsItsStatus()
    {
        var disk = new Disk();
        Assert.Equal(SimulatedVirtioBlk.StatusError, disk.Request(SimulatedVirtioBlk.TypeIn, Sectors, new byte[512]));
        disk.Device.BadSector = 2;
        Assert.Equal(SimulatedVirtioBlk.StatusError, disk.Request(SimulatedVirtioBlk.TypeIn, 1, new byte[1024]));
        Assert.Equal(SimulatedVirtioBlk.StatusOk, disk.Request(SimulatedVirtioBlk.TypeIn, 3, new byte[512]));
        Assert.Equal(SimulatedVirtioBlk.StatusUnsupported, disk.Request(99, 0, new byte[512]));
        Assert.Equal(QueueSize, disk.Queue.Free);
    }

    /// <summary>#169: it still has the queue of a driver that was killed, whose memory is somebody else's by now.</summary>
    [Fact]
    public void ADeviceReachesNoMemoryUntilItIsReset()
    {
        var device = new Disk().Device;
        Assert.True(device.Configuration.Command.HasFlag(PciCommand.BusMaster));
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var next));
        Assert.False(device.Configuration.Command.HasFlag(PciCommand.BusMaster));
        Assert.Equal(Status.Ok, next!.Negotiate(0, out _));
        Assert.False(device.WasBusMasterAtReset);
        Assert.True(device.Configuration.Command.HasFlag(PciCommand.BusMaster));
    }

    [Fact]
    public void ADeviceThatNeverFinishesItsResetReachesNoMemory()
    {
        var device = new Disk().Device;
        device.Fault = VirtioFault.StuckReset;
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var next));
        Assert.Equal(Status.TimedOut, next!.Negotiate(0, out _));
        Assert.False(device.Configuration.Command.HasFlag(PciCommand.BusMaster));
    }

    /// <summary>The 16-bit indexes wrap at 65536, and the free list still has every descriptor.</summary>
    [Fact]
    public void TheQueueGoesOnPastItsIndexesWrapping()
    {
        var disk = new Disk();
        var sector = new byte[512];
        for (var i = 0; i < 66_000; i++)
            Assert.Equal(SimulatedVirtioBlk.StatusOk, disk.Request(SimulatedVirtioBlk.TypeIn, i % Sectors, sector));
        Assert.Equal(QueueSize, disk.Queue.Free);
    }

    /// <summary>One request stays with the device while far more than a ring's length of others come and go.</summary>
    [Fact]
    public void ARequestMayStayInFlightWhileManyOthersFinish()
    {
        var memory = new HostMemory();
        var queue = Queue(memory, 4);
        Assert.Equal(Status.Ok, queue.Add([new(0x1000, 8, true)], out var slow));
        queue.Publish();
        ushort used = 0;
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(Status.Ok, queue.Add([new(0x2000, 8, false), new(0x3000, 8, true)], out var quick));
            Assert.NotEqual(slow, quick);
            queue.Publish();
            Use(memory, queue, ref used, (uint)quick, 8);
            Assert.True(queue.TryTake(out var taken, out _));
            Assert.Equal(quick, taken);
        }

        Use(memory, queue, ref used, (uint)slow, 5);
        Assert.True(queue.TryTake(out var last, out var written));
        Assert.Equal((slow, 5u), (last, written));
        Assert.Equal(4, queue.Free);
    }

    [Fact]
    public void AFullQueueAndABadRequestAreRefused()
    {
        var queue = Queue(new HostMemory(), 2);
        Assert.Equal(Status.InvalidArgument, queue.Add([], out _));
        Assert.Equal(Status.InvalidArgument, queue.Add([new(0x1000, 0, false)], out _));
        Assert.Equal(Status.InvalidArgument, queue.Add([new(0x1000, 1, true), new(0x2000, 1, false)], out _));
        Assert.Equal(Status.InvalidArgument, queue.Add([new(1, 1, false), new(2, 1, false), new(3, 1, false)], out _));
        Assert.Equal(Status.Ok, queue.Add([new(0x1000, 1, false), new(0x2000, 1, true)], out _));
        Assert.Equal(Status.WouldBlock, queue.Add([new(0x1000, 1, false)], out _));
        Assert.Equal(Status.InvalidArgument, Virtqueue.Create(new HostMemory().Allocate(4096), 3, out _));
        Assert.Equal(Status.InvalidArgument, Virtqueue.Create(new HostMemory().Allocate(16), 8, out _));
    }

    /// <summary>A device may not use a request it has not been shown yet.</summary>
    [Fact]
    public void ARequestNotYetPublishedCannotBeUsed()
    {
        var memory = new HostMemory();
        var queue = Queue(memory, 4);
        Assert.Equal(Status.Ok, queue.Add([new(0x1000, 8, true)], out _));
        queue.Publish();
        Assert.Equal(Status.Ok, queue.Add([new(0x2000, 8, true)], out var hidden));
        ushort used = 0;
        Use(memory, queue, ref used, (uint)hidden, 0);
        Assert.False(queue.TryTake(out _, out _));
        Assert.True(queue.IsBroken);
    }

    [Theory]
    [InlineData(VirtioFault.WrongRequest)]
    [InlineData(VirtioFault.TooLong)]
    [InlineData(VirtioFault.TooMany)]
    [InlineData(VirtioFault.Twice)]
    public void ADeviceThatLiesAboutItsWorkBreaksTheQueue(VirtioFault fault)
    {
        var disk = new Disk();
        disk.Device.Fault = fault;
        Assert.Null(disk.Request(SimulatedVirtioBlk.TypeIn, 0, new byte[512]));
        Assert.True(disk.Queue.IsBroken);
        Assert.Equal(Status.InvalidHandle, disk.Queue.Add([new(0x1000, 1, false)], out _));
        Assert.False(disk.Queue.Publish());
    }

    /// <summary>With two in flight the count alone does not show it: the second use names a request already given back.</summary>
    [Fact]
    public void ARequestUsedTwiceIsGivenBackOnce()
    {
        var memory = new HostMemory();
        var queue = Queue(memory, 4);
        Assert.Equal(Status.Ok, queue.Add([new(0x1000, 8, true)], out var first));
        Assert.Equal(Status.Ok, queue.Add([new(0x2000, 8, true)], out _));
        queue.Publish();
        ushort used = 0;
        Use(memory, queue, ref used, (uint)first, 1);
        Use(memory, queue, ref used, (uint)first, 1);
        Assert.True(queue.TryTake(out var taken, out _));
        Assert.Equal(first, taken);
        Assert.False(queue.TryTake(out _, out _));
        Assert.True(queue.IsBroken);
    }

    [Theory]
    [InlineData(VirtioFault.StuckReset, Status.TimedOut)]
    [InlineData(VirtioFault.RefusesFeatures, Status.NotImplemented)]
    public void ADeviceThatDoesNotStartIsReported(VirtioFault fault, Status expected)
    {
        var device = new SimulatedVirtioBlk(new HostMemory(), Sectors) { Fault = fault };
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var opened));
        var transport = opened!;
        Assert.Equal(expected, transport.Negotiate(0, out _));
    }

    [Fact]
    public void ALegacyOnlyDeviceIsRefused()
    {
        var device = new SimulatedVirtioBlk(new HostMemory(), Sectors) { Features = 0 };
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var opened));
        var transport = opened!;
        Assert.Equal(Status.NotImplemented, transport.Negotiate(0, out _));
        Assert.True(device.State.HasFlag(VirtioStatus.Failed));
    }

    [Fact]
    public void AVectorTheDeviceCannotMapIsReported()
    {
        var memory = new HostMemory();
        var device = new SimulatedVirtioBlk(memory, Sectors) { Fault = VirtioFault.NoVectors };
        Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var opened));
        var transport = opened!;
        Assert.Equal(Status.Ok, transport.Negotiate(0, out _));
        var queue = Queue(memory, QueueSize);
        Assert.Equal(Status.QuotaExceeded, transport.EnableQueue(0, queue, 0));
        Assert.Equal(Status.Ok, transport.EnableQueue(0, queue, VirtioPciDevice.NoVector));
        Assert.Equal(Status.NotFound, transport.EnableQueue(1, queue, VirtioPciDevice.NoVector));
    }

    /// <summary>Structures past their BAR, a missing BAR, and a capability list that loops: a status, never an access outside.</summary>
    [Fact]
    public void BadCapabilitiesAreRefused()
    {
        var device = new SimulatedVirtioBlk(new HostMemory(), Sectors);
        Assert.Equal(Status.InvalidArgument, VirtioPciDevice.Open(device.Configuration, _ => null, out _));

        device.Configuration.Space.Write32(0x40 + 8, 0xFFFF_FFF0);
        Assert.Equal(Status.InvalidArgument, VirtioPciDevice.Open(device.Configuration, device.Bar, out _));

        device = new SimulatedVirtioBlk(new HostMemory(), Sectors);
        device.Configuration.Space.Write8(0x54 + 1, 0x40);      // back to the first, so notify is never reached
        Assert.Equal(Status.NotFound, VirtioPciDevice.Open(device.Configuration, device.Bar, out _));
    }

    [Fact]
    public void ARemovedDeviceIsUnusable()
    {
        var disk = new Disk();
        Assert.False(disk.Transport.IsUnusable);
        disk.Device.Remove();
        Assert.True(disk.Transport.IsUnusable);
        Assert.Equal(Status.DeviceRemoved, disk.Transport.Reset());
    }

    private static Virtqueue Queue(HostMemory memory, int size)
    {
        Assert.Equal(Status.Ok, Virtqueue.Create(memory.Allocate(Virtqueue.BytesFor(size)), size, out var queue));
        return queue!;
    }

    // The device's side by hand: one used entry.
    private static void Use(HostMemory memory, Virtqueue queue, ref ushort used, uint id, uint length)
    {
        var element = memory.At(queue.UsedAddress + 4 + 8 * (ulong)(used % queue.Size), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(element, id);
        BinaryPrimitives.WriteUInt32LittleEndian(element[4..], length);
        used++;
        BinaryPrimitives.WriteUInt16LittleEndian(memory.At(queue.UsedAddress + 2, 2), used);
    }

    /// <summary>A minimal block driver over the SDK: one request at a time.</summary>
    private sealed class Disk
    {
        private readonly DmaBuffer _buffer;

        public Disk()
        {
            var memory = new HostMemory();
            Device = new SimulatedVirtioBlk(memory, Sectors);
            Assert.Equal(Status.Ok, VirtioPciDevice.Open(Device.Configuration, Device.Bar, out var transport));
            Transport = transport!;
            Assert.Equal(Status.Ok, Transport.Negotiate(SimulatedVirtioBlk.FeatureFlush | 1UL << 40, out var accepted));
            Assert.Equal(SimulatedVirtioBlk.FeatureFlush | VirtioPciDevice.FeatureVersion1, accepted);
            Assert.Equal(64, Transport.MaxQueueSize(0));
            Assert.Equal(Status.Ok, Transport.UseMsiX(Device.Interrupt.MsiAddress, Device.Interrupt.MsiData));
            Queue = VirtioTests.Queue(memory, QueueSize);
            Assert.Equal(Status.Ok, Transport.EnableQueue(0, Queue, 0));
            Transport.Start();
            Assert.True(Transport.TryReadConfig64(0, out var capacity));
            Capacity = capacity;
            _buffer = memory.Allocate(16 + 4096 + 1);
        }

        public SimulatedVirtioBlk Device { get; }

        public VirtioPciDevice Transport { get; }

        public Virtqueue Queue { get; }

        public ulong Capacity { get; }

        /// <summary>The device's status byte, or null when the queue gave nothing back.</summary>
        public byte? Request(uint type, int sector, byte[] data)
        {
            var header = _buffer.Span[..16];
            header.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(header, type);
            BinaryPrimitives.WriteUInt64LittleEndian(header[8..], (ulong)sector);
            var reads = type != SimulatedVirtioBlk.TypeOut;
            if (!reads)
                data.CopyTo(_buffer.Span[16..]);
            var at = _buffer.PhysicalAddress;
            var status = new VirtqueueSegment(at + 16 + (ulong)data.Length, 1, true);
            VirtqueueSegment[] segments = data.Length == 0
                ? [new(at, 16, false), status]
                : [new(at, 16, false), new(at + 16, (uint)data.Length, reads), status];
            Assert.Equal(Status.Ok, Queue.Add(segments, out var request));
            if (Queue.Publish())
                Transport.Notify(0);
            if (!Queue.TryTake(out var taken, out _))
                return null;
            Assert.Equal(request, taken);
            if (reads)
                _buffer.Span.Slice(16, data.Length).CopyTo(data);
            return _buffer.Span[16 + data.Length];
        }
    }
}
