using DotOS.Abi;
using DotOS.Drivers.Net;
using DotOS.Drivers.Net.E1000e;
using DotOS.Interfaces;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Net;

/// <summary>The e1000e driver (#87) with a simulated card.</summary>
[Collection(BlockCollection.Name)]
public sealed class E1000eTests
{
    private const uint IsChecked = 1 << 5;
    private const uint IsUnchecked = 1 << 2;
    private const uint IsWrong = 1 << 29;
    private const uint IsDamaged = 1 << 24;

    private static byte[] Frame(int length, int seed) => NetClient.Frame(length, seed);

    [Fact]
    public void ACardSaysWhatItIsAndCan()
    {
        using var driver = new Driver();
        Assert.Equal((SimulatedE1000e.Address, 1500, NetOffloads.SendChecksum | NetOffloads.ReceiveChecksum), (driver.Card.Address, driver.Card.Mtu, driver.Card.Offloads));
        driver.Move();
        Assert.Equal(Status.Ok, driver.Session.GetLink(out var isUp, out var speed));
        Assert.Equal((true, 1_000_000_000UL), (isUp, speed));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x0100UL << 40 | 1)]
    public void OneWithoutAnAddressIsRefused(ulong address)
    {
        var memory = new HostMemory();
        var device = new SimulatedE1000e(memory) { OwnAddress = address };
        Assert.Equal(Status.InvalidArgument, Driver.TryOpen(memory, device, out _));
        Assert.False(device.MayUseMemory);
    }

    [Fact]
    public void OneThatDoesNotComeOutOfItsResetIsRefused()
    {
        var memory = new HostMemory();
        var device = new SimulatedE1000e(memory) { IsStuck = true };
        Assert.Equal(Status.TimedOut, Driver.TryOpen(memory, device, out _));
        Assert.False(device.MayUseMemory);
    }

    [Theory]
    [InlineData(0x1940, 0x1340)]            // powered down: awake, and to negotiate
    [InlineData(0x1140, 0x1140)]
    public void ThePhyIsWoken(int before, int after)
    {
        var memory = new HostMemory();
        var device = new SimulatedE1000e(memory) { PhyControl = (ushort)before };
        Assert.Equal(Status.Ok, Driver.TryOpen(memory, device, out _));
        Assert.Equal(after, device.PhyControl);
        Assert.Equal(0u, device.Register(0x0F00) & 1 << 5);
    }

    [Fact]
    public void ACardThatIsStoppedUsesNoMemory()
    {
        var driver = new Driver();
        Assert.True(driver.Device.IsReceiving);
        driver.Dispose();
        Assert.False(driver.Device.IsReceiving);
        Assert.False(driver.Device.MayUseMemory);
    }

    [Fact]
    public void FramesAreTheSameOnBothSides()
    {
        using var driver = new Driver();
        var random = new Random(82574);
        for (var round = 0; round < 60; round++)
        {
            var frames = Enumerable.Range(0, random.Next(1, 100)).Select(_ => Frame(random.Next(60, 1519), random.Next())).ToArray();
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

    /// <summary>With nothing of the frame that was in the memory before.</summary>
    [Fact]
    public void AShortFrameIsFilledUpWithZeros()
    {
        using var driver = new Driver();
        for (var i = 0; i < 200; i++)
        {
            driver.Client.Send(Frame(200, i));
            driver.Move();
            driver.Client.Fetch();
        }

        driver.Device.Sent.Clear();
        driver.Client.Send(Frame(14, 1));
        driver.Move();
        Assert.Equal([.. Frame(14, 1), .. new byte[46]], Assert.Single(driver.Device.Sent).Bytes);
    }

    [Theory]
    [InlineData(34, 16, 1000, true)]
    [InlineData(54, 6, 1001, false)]
    [InlineData(239, 16, 700, true)]
    internal void TheCardIsToldWhereAChecksumGoes(int start, int offset, int length, bool isTcp)
    {
        using var driver = new Driver();
        // Between those of another kind, and more than a ring has room for.
        for (var i = 0; i < 300; i++)
        {
            driver.Client.SendOne(Frame(length, i), new NetFrame(length, NetFrameFlags.NeedsChecksum, start, offset));
            driver.Client.SendOne(Frame(100, i), new NetFrame(100));
            if (i % 3 == 0)
                driver.Client.SendOne(Frame(100, i), new NetFrame(100, NetFrameFlags.NeedsChecksum, 20, 6));
            driver.Move();
            driver.Client.Fetch();
            var sent = driver.Device.Sent;
            Assert.Equal(i % 3 == 0 ? 3 : 2, sent.Count);
            Assert.Equal((start, start + offset, isTcp), (sent[0].ChecksumStart, sent[0].ChecksumAt, sent[0].IsTcp));
            Assert.Equal(Frame(length, i), sent[0].Bytes);
            Assert.Equal((-1, Frame(100, i).Length), (sent[1].ChecksumStart, sent[1].Bytes.Length));
            if (i % 3 == 0)
                Assert.Equal((20, 26, false), (sent[2].ChecksumStart, sent[2].ChecksumAt, sent[2].IsTcp));
            sent.Clear();
        }
    }

    /// <summary>Behind headers of more than the card can count, and in a frame that is filled up (#182), the driver works it out: the sum over all is then 0xFFFF (RFC 1071).</summary>
    [Theory]
    [InlineData(240, 16, 700)]
    [InlineData(300, 6, 701)]
    [InlineData(300, 6, 308)]
    [InlineData(34, 16, 54)]
    [InlineData(34, 16, 59)]
    internal void AChecksumTheCardDoesNotDoIsFilledIn(int start, int offset, int length)
    {
        using var driver = new Driver();
        for (var seed = 0; seed < 100; seed++)
        {
            driver.Client.SendOne(Frame(length, seed), new NetFrame(length, NetFrameFlags.NeedsChecksum, start, offset));
            driver.Move();
            driver.Client.Fetch();
            var (bytes, at, _, _) = driver.Device.Sent[^1];
            Assert.Equal(-1, at);
            var before = Frame(length, seed);
            Assert.All(bytes[length..], filling => Assert.Equal(0, filling));
            bytes = bytes[..length];
            long pseudo = before[start + offset] << 8 | before[start + offset + 1];
            long sum = pseudo;
            for (var i = start; i < length; i++)
                sum += (i - start) % 2 == 0 ? bytes[i] << 8 : bytes[i];
            Assert.Equal(0, sum % 0xFFFF);
            (before[start + offset], before[start + offset + 1]) = (bytes[start + offset], bytes[start + offset + 1]);
            Assert.Equal(before, bytes);
        }
    }

    [Fact]
    public void WhatACardFindsIsPassedOn()
    {
        using var driver = new Driver();
        driver.Client.GiveMemory(4);
        uint[] found = [IsChecked, 0, IsChecked | IsUnchecked, IsChecked | IsWrong, IsChecked | IsDamaged];
        for (var i = 0; i < found.Length; i++)
        {
            driver.Device.Found = found[i];
            driver.Device.Arrive(Frame(60, i));
        }

        driver.Move();
        Assert.Equal([Frame(60, 0), Frame(60, 1), Frame(60, 2), Frame(60, 3)], driver.Client.Fetch(out var flags));
        Assert.Equal([NetFrameFlags.ChecksumIsGood, NetFrameFlags.None, NetFrameFlags.None, NetFrameFlags.None], flags);
    }

    /// <summary>Whatever comes after a look interrupts, however the two fall together.</summary>
    [Fact]
    public void NothingIsMissed()
    {
        using var driver = new Driver();
        driver.Client.GiveMemory(4);
        driver.Move();
        while (driver.Device.Interrupt.Wait(1) == Status.Ok)
        {
        }

        for (var i = 0; i < 50; i++)
        {
            driver.Device.Arrive(Frame(60, i));
            Assert.Equal(Status.Ok, driver.Device.Interrupt.Wait(1));
            // Between the interrupt and the look.
            driver.Device.Arrive(Frame(61, i));
            driver.Move();
            Assert.Equal([Frame(60, i), Frame(61, i)], driver.Client.Fetch());
            driver.Client.GiveMemory(4);
            driver.Device.Interrupt.Wait(1);
        }
    }

    [Fact]
    public void WithoutALinkFramesAreLostAndMemoryComesBack()
    {
        using var driver = new Driver();
        driver.Move();
        driver.Device.Fault = E1000eFault.Hangs;
        driver.Client.Send(Frame(60, 1));
        driver.Move();
        Assert.Equal(1, driver.Card.Unsent);
        driver.Device.SetLink(false);
        driver.Client.Send(Frame(60, 2));
        driver.Move();
        Assert.False(driver.Client.IsUp);
        Assert.Equal(0, driver.Card.Unsent);                        // it waits for the link, and has not stopped
        Assert.Equal((Status.Ok, NetBatchKind.Sent), (driver.Session.NextEnded(out var kind, out _, out var first), kind));
        Assert.Equal((Status.Ok, NetBatchKind.Sent), (driver.Session.NextEnded(out kind, out _, out var second), kind));
        PageBuffer(first, second);
        driver.Device.GoOn();
        driver.Device.SetLink(true);
        driver.Client.Send(Frame(60, 3));
        driver.Move();
        Assert.True(driver.Client.IsUp);
        Assert.Equal([Frame(60, 1), Frame(60, 3)], driver.Device.Sent.Select(each => each.Bytes));

        static void PageBuffer(params DotOS.Ipc.MemoryObject[] all) => Assert.All(all, each => NetBatch.Open(each, 1, out _)!.Close());
    }

    /// <summary>The worker's thread starts a card again that breaks its rules, or does not send, and frames flow as before.</summary>
    [Theory]
    [InlineData(E1000eFault.Hangs)]
    [InlineData(E1000eFault.TooLong)]
    [InlineData(E1000eFault.InPieces)]
    public void ACardThatFailsIsStartedAgain(E1000eFault fault)
    {
        using var driver = new Driver();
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
                    driver.Client.Send(Frame(60, 1));
                    driver.Device.Arrive(Frame(60, 9));
                    break;
                case 10:
                    driver.Device.Fault = E1000eFault.None;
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
        Assert.Equal(2, driver.Device.Resets);
        Assert.Equal([fault == E1000eFault.Hangs ? "the card does not send; starting it again" : "the card broke its rules; starting it again"], lines);
        Assert.Equal([Frame(60, 2), Frame(1514, 3)], driver.Device.Sent.Select(each => each.Bytes));
        Assert.Equal([Frame(70, 4)], driver.Client.Fetch());
    }

    /// <summary>#109: the card has no memory while the machine sleeps, and the same session goes on after it.</summary>
    [Fact]
    public void ACardGoesOnAfterASleep()
    {
        using var driver = new Driver();
        var turns = 0;
        var lines = new List<string>();
        NetWorker worker = null!;
        worker = new NetWorker(driver.Card, driver.Session, _ =>
        {
            switch (++turns)
            {
                case 1 or 3:
                    Assert.True(driver.Client.IsUp);
                    worker.Suspend();
                    Assert.False(driver.Device.MayUseMemory);
                    Assert.False(driver.Client.IsUp);
                    driver.Device.LosePower();
                    driver.Client.Send(Frame(60, (byte)turns));
                    worker.Resume();
                    break;
                case 2 or 4:
                    Assert.True(driver.Device.MayUseMemory);
                    Assert.Equal([Frame(60, (byte)(turns - 1))], driver.Device.Sent.Select(each => each.Bytes));
                    driver.Device.Sent.Clear();
                    driver.Client.GiveMemory(4);
                    driver.Device.Arrive(Frame(70, 4));
                    if (turns == 2)
                        break;
                    worker.Stop();
                    break;
            }

            return true;
        }, true, () => 0, lines.Add);
        worker.Run();
        Assert.Empty(lines);
    }

    [Fact]
    public void OneThatIsPulledOutEndsTheWorker()
    {
        using var driver = new Driver();
        var turns = 0;
        new NetWorker(driver.Card, driver.Session, _ =>
        {
            Assert.InRange(++turns, 1, 20);
            driver.Device.Gone = true;
            return true;
        }, true, () => 0, _ => { }).Run();
        Assert.False(driver.Client.IsUp);
    }

    private sealed class Driver : IDisposable
    {
        public Driver()
        {
            var memory = new HostMemory();
            Device = new SimulatedE1000e(memory);
            Assert.Equal(Status.Ok, TryOpen(memory, Device, out var card));
            Card = card!;
            Session = new NetSession(Card.Address, Card.Mtu, Card.Offloads, () => { });
            Client = new NetClient(Session);
        }

        public SimulatedE1000e Device { get; }

        public E1000eCard Card { get; }

        public NetSession Session { get; }

        public NetClient Client { get; }

        public static Status TryOpen(HostMemory memory, SimulatedE1000e device, out E1000eCard? card) =>
            E1000eCard.Open(device, bytes => memory.Allocate(bytes), true, isOn => device.MayUseMemory = isOn, out card);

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
