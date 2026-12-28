using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.Drivers.Net;
using DotKernel.Drivers.Net.VirtioNet;
using DotKernel.Interfaces;
using DotKernel.Sdk.Testing;
using DotKernel.Tests.Analyzers.Block;
using Xunit;

namespace DotKernel.Tests.Analyzers.Net;

/// <summary>The virtio-net driver (#87) with a simulated card.</summary>
[Collection(BlockCollection.Name)]
public sealed class VirtioNetTests
{
    private const ulong Usual = SimulatedVirtioNet.Usual;

    private static byte[] Frame(int length, int seed) => NetClient.Frame(length, seed);

    [Fact]
    public void ACardSaysWhatItIsAndCan()
    {
        using var driver = new Driver(Usual);
        Assert.Equal(SimulatedVirtioNet.Address, driver.Card.Address);
        Assert.Equal(1500, driver.Card.Mtu);
        Assert.Equal(NetOffloads.SendChecksum | NetOffloads.ReceiveChecksum | NetOffloads.Segment4 | NetOffloads.Segment6, driver.Card.Offloads);
        using var plain = new Driver(0);
        Assert.Equal((0xAAUL, 1500, NetOffloads.None), (plain.Card.Address, plain.Card.Mtu, plain.Card.Offloads));
        plain.Move();
        Assert.True(plain.Client.IsUp);
        using var small = new Driver(Usual, queueSize: 32, mtu: 1280);
        Assert.Equal((1280, NetOffloads.SendChecksum | NetOffloads.ReceiveChecksum), (small.Card.Mtu, small.Card.Offloads));
    }

    [Theory]
    [InlineData(2, 1500)]
    [InlineData(256, 67)]
    [InlineData(256, 9000)]
    public void OneThatCannotBeDrivenIsRefused(int queueSize, int mtu)
    {
        var (status, _, _) = Driver.TryOpen(new HostMemory(), Usual, (ushort)queueSize, mtu);
        Assert.Equal(Status.NotImplemented, status);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(16)]
    [InlineData(256)]
    [InlineData(1024)]
    public void FramesAreTheSameOnBothSides(int queueSize)
    {
        using var driver = new Driver(Usual, (ushort)queueSize);
        var random = new Random(queueSize);
        for (var round = 0; round < 60; round++)
        {
            var frames = Enumerable.Range(0, random.Next(1, 100)).Select(_ => Frame(random.Next(14, 1519), random.Next())).ToArray();
            driver.Client.GiveMemory(4);
            foreach (var part in frames.Chunk(30))
                driver.Client.Send(part);
            driver.Device.Arrive(frames);
            var got = new List<byte[]>();
            for (var turns = 0; driver.Device.Sent.Count < frames.Length || got.Count < frames.Length; turns++)
            {
                Assert.InRange(turns, 0, 1000);
                driver.Move();
                got.AddRange(driver.Client.Fetch());
                driver.Client.GiveMemory(4);
            }

            Assert.Equal(frames, driver.Device.Sent.Select(each => each.Bytes));
            Assert.Equal(frames, got);
            driver.Device.Sent.Clear();
        }

        Assert.Equal((0UL, 0UL), (driver.Session.Dropped, driver.Session.Refused));
    }

    [Theory]
    [InlineData(NetFrameFlags.NeedsChecksum, 34, 16, 0, 500, 0)]
    [InlineData(NetFrameFlags.NeedsChecksum | NetFrameFlags.Segment4, 34, 16, 1448, 60_000, 1)]
    [InlineData(NetFrameFlags.NeedsChecksum | NetFrameFlags.Segment6, 54, 16, 1428, NetSession.MaxLongFrameBytes, 4)]
    internal void TheCardIsToldWhatToDo(NetFrameFlags flags, int start, int offset, int segment, int length, byte kind)
    {
        using var driver = new Driver(Usual);
        var bytes = Frame(length, 5);
        bytes[start + 12] = 0x80;           // a TCP header of 32 bytes
        for (var i = 0; i < 20; i++)
        {
            driver.Client.SendOne(bytes, new NetFrame(length, flags, start, offset, segment));
            driver.Move();
            driver.Client.Fetch();
        }

        Assert.Equal(20, driver.Device.Sent.Count);
        Assert.All(driver.Device.Sent, sent =>
        {
            Assert.Equal(bytes, sent.Bytes);
            Assert.Equal((1, kind, start, offset, segment), (sent.Flags, sent.Segment, sent.ChecksumStart, sent.ChecksumOffset, sent.SegmentBytes));
            Assert.Equal(kind == 0 ? 0 : start + 32, sent.HeaderLength);
        });
    }

    [Fact]
    public void WhatACardGivesIsChecked()
    {
        using var driver = new Driver(Usual);
        driver.Client.GiveMemory(4);
        driver.Device.Header = (2, 0);
        driver.Device.Arrive(Frame(60, 1));
        driver.Device.Header = (0, 1);
        driver.Device.Arrive(Frame(60, 2));             // a long one, which nobody asked for
        driver.Device.Header = (0, 0);
        driver.Device.Claims = 25;                      // shorter than any frame
        driver.Device.Arrive(Frame(60, 3));
        driver.Device.Claims = 0;
        driver.Device.Arrive(Frame(60, 4));
        driver.Device.Arrive(Frame(60, 5));
        driver.Move();
        Assert.Equal([Frame(60, 1), Frame(60, 5)], driver.Client.Fetch(out var flags));
        Assert.Equal([NetFrameFlags.ChecksumIsGood, NetFrameFlags.None], flags);
    }

    [Fact]
    public void TheLinkIsFollowed()
    {
        using var driver = new Driver(Usual);
        driver.Move();
        Assert.True(driver.Client.IsUp);
        while (driver.Device.Interrupt.Wait(1) == Status.Ok)
        {
        }

        driver.Device.SetLink(false);
        Assert.Equal(Status.Ok, driver.Device.Interrupt.Wait(1));
        driver.Move();
        Assert.False(driver.Client.IsUp);
        driver.Device.SetLink(true);
        driver.Move();
        Assert.True(driver.Client.IsUp);
    }

    /// <summary>The worker's thread starts a card again that breaks the queue's rules, or does not send, and frames flow as before.</summary>
    [Theory]
    [InlineData(VirtioFault.WrongRequest)]
    [InlineData(VirtioFault.TooLong)]
    [InlineData(VirtioFault.TooMany)]
    [InlineData(VirtioFault.Twice)]
    [InlineData(VirtioFault.None)]
    public void ACardThatFailsIsStartedAgain(VirtioFault fault)
    {
        using var driver = new Driver(Usual);
        ulong now = 0;
        var lines = new List<string>();
        var turns = 0;
        NetWorker worker = null!;
        worker = new NetWorker(driver.Card, driver.Session, _ =>
        {
            turns++;
            now += 1000;
            switch (turns)
            {
                case 1:
                    driver.Device.Fault = fault;
                    driver.Device.Hangs = fault == VirtioFault.None;
                    driver.Client.Send(Frame(60, 1));
                    break;
                case 10:
                    (driver.Device.Fault, driver.Device.Hangs) = (VirtioFault.None, false);
                    driver.Device.Sent.Clear();
                    driver.Client.Fetch();
                    driver.Client.GiveMemory(4);
                    driver.Client.Send(Frame(60, 2), Frame(1514, 3));
                    driver.Device.Arrive(Frame(70, 4));
                    break;
                case 12:
                    worker.Stop();
                    break;
            }

            return true;
        }, true, () => now, lines.Add);
        worker.Run();
        Assert.Contains(fault == VirtioFault.None ? "the card does not send; starting it again" : "the card broke its rules; starting it again", lines);
        Assert.Equal([Frame(60, 2), Frame(1514, 3)], driver.Device.Sent.Select(each => each.Bytes));
        Assert.Equal([Frame(70, 4)], driver.Client.Fetch());
    }

    [Fact]
    public void OneThatIsPulledOutEndsTheWorker()
    {
        using var driver = new Driver(Usual);
        var lines = new List<string>();
        var turns = 0;
        new NetWorker(driver.Card, driver.Session, _ =>
        {
            Assert.InRange(++turns, 1, 20);
            driver.Device.Remove();
            return true;
        }, true, () => 0, lines.Add).Run();
        Assert.False(driver.Client.IsUp);
    }

    private sealed class Driver : IDisposable
    {
        public Driver(ulong features, ushort queueSize = 256, int mtu = 1500)
        {
            (var status, Device, var card) = TryOpen(new HostMemory(), features, queueSize, mtu);
            Assert.Equal(Status.Ok, status);
            Card = card!;
            Session = new NetSession(Card.Address, Card.Mtu, Card.Offloads, () => { });
            Client = new NetClient(Session);
        }

        public SimulatedVirtioNet Device { get; }

        public VirtioCard Card { get; }

        public NetSession Session { get; }

        public NetClient Client { get; }

        public static (Status, SimulatedVirtioNet, VirtioCard?) TryOpen(HostMemory memory, ulong features, ushort queueSize, int mtu)
        {
            var device = new SimulatedVirtioNet(memory, features, queueSize, mtu);
            Assert.Equal(Status.Ok, VirtioPciDevice.Open(device.Configuration, device.Bar, out var transport));
            Assert.Equal(Status.Ok, transport!.UseMsiX(device.Interrupt.MsiAddress, device.Interrupt.MsiData));
            return (VirtioCard.Open(transport, bytes => memory.Allocate(bytes), 0, 0xAA, out var card), device, card);
        }

        public void Move()
        {
            while (Card.Move(Session) is var progress && progress != NetProgress.Idle)
                Assert.Equal(NetProgress.More, progress);
        }

        public void Dispose()
        {
            Card.Stop();
            Client.Dispose();
        }
    }
}
