using DotOS.Abi;
using DotOS.Drivers.Net;
using DotOS.Drivers.Net.MicrochipNet;
using DotOS.Drivers.Usb;
using DotOS.Interfaces;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.Usb;
using Xunit;

namespace DotOS.Tests.Analyzers.Net;

/// <summary>The microchip-net driver (#134) with simulated chips, on the real <c>xhci</c> driver and a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class MicrochipNetTests
{
    private const ulong Given = 0x0302_01EB_27B8;               // b8:27:eb:01:02:03
    private const ulong Stored = 0x0605_0400_5442;
    private const ulong Chance = 0x1234_5678_9ABC_DEFF;
    private const ulong MadeUp = 0x5678_9ABC_DEFE;              // of one machine, and locally administered

    private static readonly byte[] Memory = [0xA5, 0x42, 0x54, 0x00, 0x04, 0x05, 0x06, 0x99];

    private static byte[] Frame(int length, int seed) => NetClient.Frame(length, seed);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FramesAreTheSameOnBothSides(bool isGigabit)
    {
        using var bus = new Bus(isGigabit);
        using var driver = bus.Drive();
        Assert.Equal((Given, 1500, NetOffloads.None), (driver.Card.Address, driver.Card.Mtu, driver.Card.Offloads));
        Assert.Equal(Given, bus.Ask(() => bus.Chip.Address));
        bus.Xhci.Until(() => driver.Link == (true, isGigabit ? 1_000_000_000UL : 100_000_000UL), "a link");
        var random = new Random(134);
        for (var round = 0; round < 12; round++)
        {
            // Those that fill whole packets with their head are the ones that need more to be seen to end.
            var frames = Enumerable.Range(0, random.Next(1, 60)).Select(_ => Frame(random.Next(4) == 0 ? (512 * random.Next(1, 3)) - 8 : random.Next(60, 1519), random.Next())).ToArray();
            driver.Client.GiveMemory(8);
            foreach (var part in frames.Chunk(30))
                driver.Client.Send(part);
            bus.Do(() => bus.Chip.Arrive(frames));
            var got = new List<byte[]>();
            bus.Xhci.Until(() =>
            {
                got.AddRange(driver.Client.Fetch());
                driver.Client.GiveMemory(8);
                return got.Count >= frames.Length && bus.Ask(() => bus.Chip.Sent.Count) >= frames.Length;
            }, "every frame");
            Assert.Equal(frames, got);
            Assert.Equal(frames, bus.Ask(() => bus.Chip.Sent.ToArray()));
            bus.Do(bus.Chip.Sent.Clear);
        }

        Assert.Equal((0UL, 0UL, 1), (driver.Session.Dropped, driver.Session.Refused, bus.Chip.Resets));
        Assert.Empty(driver.Lines);
    }

    public static TheoryData<bool, ulong, byte[]?, ulong> Addresses
    {
        get
        {
            var all = new TheoryData<bool, ulong, byte[]?, ulong>();
            foreach (var isGigabit in (bool[])[false, true])
            {
                all.Add(isGigabit, Given, Memory, Given);
                all.Add(isGigabit, 0, Memory, Stored);
                all.Add(isGigabit, 0xFFFF_FFFF_FFFF, Memory, Stored);
                all.Add(isGigabit, 1UL << 48, Memory, Stored);
                all.Add(isGigabit, 0, null, MadeUp);
                all.Add(isGigabit, 0, [0xFF, .. Memory[1..]], MadeUp);
                all.Add(isGigabit, 0, [0xA5, 0, 0, 0, 0, 0, 0], MadeUp);
                all.Add(isGigabit, 0, [0xA5, 0x43, 0, 0, 0, 0, 1], MadeUp);
            }

            return all;
        }
    }

    [Theory]
    [MemberData(nameof(Addresses))]
    public void TheAddressIsTheFirmwaresOrTheBoardsOrMadeUp(bool isGigabit, ulong given, byte[]? memory, ulong expected)
    {
        using var bus = new Bus(isGigabit, memory);
        using var driver = bus.Drive(given);
        Assert.Equal((expected, expected), (driver.Card.Address, bus.Ask(() => bus.Chip.Address)));
    }

    [Theory]
    [InlineData(true, 1000, true, true)]
    [InlineData(true, 100, true, false)]
    [InlineData(true, 100, false, false)]
    [InlineData(true, 10, true, true)]
    [InlineData(true, 10, false, false)]
    [InlineData(false, 100, true, true)]
    [InlineData(false, 100, false, false)]
    [InlineData(false, 10, true, false)]
    [InlineData(false, 10, false, true)]
    public void TheLinkIsFollowed(bool isGigabit, int megabits, bool isFull, bool hasPause)
    {
        using var bus = new Bus(isGigabit);
        bus.Do(() => bus.Chip.Partner(0));
        using var driver = bus.Drive();
        for (var i = 0; i < 3; i++)
        {
            bus.Xhci.Skipped += 1_000;
            bus.Xhci.Until(() => driver.Link == (false, 0UL), "no link");
            // Nobody gets it, and its memory comes back.
            driver.Client.Send(Frame(100, i));
            bus.Xhci.Until(() => driver.Session.NextEnded(out _, out _, out var memory) == Status.Ok && Close(memory), "the frame's memory");
            bus.Do(() => bus.Chip.Partner(megabits, isFull, hasPause));
            bus.Xhci.Skipped += 1_000;
            bus.Xhci.Until(() => driver.Link == (true, (ulong)megabits * 1_000_000), "a link");
            Assert.Equal((isGigabit ? megabits : 0, isFull, isFull && hasPause), bus.Ask(() => bus.Chip.Speed));
            bus.Do(() => bus.Chip.Partner(0));
        }

        Assert.Empty(bus.Chip.Sent);
        Assert.Empty(driver.Lines);

        static bool Close(DotOS.Ipc.MemoryObject memory)
        {
            NetBatch.Open(memory, 1, out _)!.Close();
            return true;
        }
    }

    /// <summary>The cable was out and in again between two looks, and what is at its end is another.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AShortLossOfTheLinkChangesNothing(bool isGigabit)
    {
        using var bus = new Bus(isGigabit);
        using var driver = bus.Drive();
        driver.Exchange(bus, 1);
        bus.Do(() => bus.Chip.Partner(0));
        bus.Do(() => bus.Chip.Partner(100));
        bus.Xhci.Skipped += 1_000;
        bus.Xhci.Until(() => driver.Link == (true, 100_000_000UL), "the other link");
        driver.Exchange(bus, 2);
        Assert.Empty(driver.Lines);
    }

    [Theory]
    [InlineData(false, ChipFault.ResetHangs)]
    [InlineData(true, ChipFault.ResetHangs)]
    [InlineData(false, ChipFault.PhyResetHangs)]
    [InlineData(true, ChipFault.PhyResetHangs)]
    [InlineData(false, ChipFault.PhyIsBusy)]
    [InlineData(true, ChipFault.PhyIsBusy)]
    [InlineData(false, ChipFault.MemoryHangs)]
    [InlineData(true, ChipFault.MemoryHangs)]
    public void AChipThatHangsIsGivenUp(bool isGigabit, ChipFault fault)
    {
        using var bus = new Bus(isGigabit);
        bus.Do(() => bus.Chip.Fault = fault);
        Assert.Equal(Status.TimedOut, bus.TryDrive(0, out _));
    }

    [Theory]
    [InlineData(false, SimulatedMicrochip.In, true)]
    [InlineData(true, SimulatedMicrochip.In, false)]
    [InlineData(false, SimulatedMicrochip.Out, false)]
    [InlineData(true, SimulatedMicrochip.Out, true)]
    public void AfterAnErrorItGoesOn(bool isGigabit, byte endpoint, bool isHalted)
    {
        using var bus = new Bus(isGigabit);
        using var driver = bus.Drive();
        for (var i = 1; i < 4; i++)
        {
            driver.Exchange(bus, i);
            bus.Do(() => _ = isHalted ? bus.Chip.Device.Endpoints[endpoint].IsHalted = true : bus.Chip.Device.Endpoints[endpoint].FailsOnce = true);
            driver.Client.Send(Frame(100, i));
            bus.Do(() => bus.Chip.Arrive(Frame(100, i)));
            var resets = i + 1;
            bus.Xhci.Until(() => bus.Ask(() => bus.Chip.Resets) == resets, "a reset");
            // The pause between two of them.
            bus.Xhci.Skipped += 2_000;
            driver.Settle(bus);
        }

        // Only the first is told of.
        Assert.Equal(["the card broke its rules; starting it again"], driver.Lines);
    }

    /// <summary>One or two looks at the link that go wrong are nothing; a chip that no longer answers is started again.</summary>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public void ARequestMayFail(int failures, int resets)
    {
        using var bus = new Bus(isGigabit: true);
        using var driver = bus.Drive();
        driver.Exchange(bus, 1);
        for (var i = 0; i < failures; i++)
        {
            bus.Do(() => bus.Chip.FailedRequests = 1);
            bus.Xhci.Skipped += 1_000;
            bus.Xhci.Until(() => bus.Ask(() => bus.Chip.FailedRequests) == 0, "a failed look");
        }

        bus.Xhci.Until(() => bus.Ask(() => bus.Chip.Resets) == resets, "the resets");
        bus.Xhci.Skipped += 2_000;
        driver.Settle(bus);
        Assert.Equal(resets, bus.Ask(() => bus.Chip.Resets));
    }

    /// <summary>The gigabit chip has to stop before it takes another speed. If it does not, a reset helps.</summary>
    [Fact]
    public void OneThatDoesNotStopIsStartedAgain()
    {
        using var bus = new Bus(isGigabit: true);
        using var driver = bus.Drive();
        driver.Exchange(bus, 1);
        bus.Do(() => bus.Chip.Fault = ChipFault.PartsDoNotStop);
        bus.Do(() => bus.Chip.Partner(100));
        bus.Xhci.Skipped += 1_000;
        bus.Xhci.Until(() => bus.Ask(() => bus.Chip.Resets) == 2, "a reset");
        bus.Do(() => bus.Chip.Fault = ChipFault.None);
        driver.Settle(bus);
        Assert.Equal((true, 100_000_000UL), driver.Link);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewDriverGoesOnWhereAnotherWasKilled(bool isGigabit)
    {
        using var bus = new Bus(isGigabit);
        for (var i = 0; i < 5; i++)
        {
            using var driver = bus.Drive();
            for (var more = 0; more <= i; more++)
                driver.Exchange(bus, more);
        }
    }

    [Fact]
    public void OneThatIsPulledOutEndsTheWorker()
    {
        using var bus = new Bus(isGigabit: false);
        using var driver = bus.Drive();
        bus.Controller.PullOut(1);
        bus.Xhci.Until(() => driver.HasEnded);
    }

    /// <summary>A frame that arrived damaged is left out, and one whose length is a lie ends its transfer. What comes next is right again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhatIsWrongIsLeftOut(bool isGigabit)
    {
        using var bus = new Bus(isGigabit);
        using var driver = bus.Drive();
        driver.Exchange(bus, 1);
        driver.Client.GiveMemory(4);
        var (good, damaged) = (bus.Chip.Block([Frame(100, 2)]), bus.Chip.Block([Frame(102, 3)], isDamaged: true));
        var lie = bus.Chip.Block([Frame(100, 4)])[..^1];
        bus.Do(() => bus.Chip.Transfer([.. Padded(good), .. Padded(damaged), .. Padded(good), .. lie]));
        bus.Do(() => bus.Chip.Transfer([]));
        bus.Do(() => bus.Chip.Transfer([1, 2, 3]));
        bus.Do(() => bus.Chip.Transfer(bus.Chip.Block([new byte[1519], Frame(99, 5)])));
        var got = new List<byte[]>();
        bus.Xhci.Until(() =>
        {
            got.AddRange(driver.Client.Fetch());
            return got.Count >= 3;
        }, "the good ones");
        Assert.Equal([Frame(100, 2), Frame(100, 2), Frame(99, 5)], got);
        Assert.Empty(driver.Lines);

        static byte[] Padded(byte[] block) => [.. block, .. new byte[(4 - (block.Length % 4)) % 4]];
    }

    /// <summary>Whatever a chip sends, no frame is outside of its transfer, and it comes to an end.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoLieGetsThrough(bool isGigabit)
    {
        var random = new Random(1341);
        var layout = isGigabit ? new Lan7800(null!).Layout : new Lan9500(null!, UsbSpeed.High).Layout;
        var frames = Enumerable.Range(0, 7).Select(i => Frame(random.Next(14, 300), i)).ToArray();
        var good = new SimulatedMicrochip(isGigabit).Block(frames);
        Assert.Equal(frames, Read(good));
        var counts = new int[64];
        for (var i = 0; i < 90_000; i++)
        {
            var said = good.ToArray();
            for (var changes = random.Next(1, 6); changes > 0; changes--)
                said[random.Next(3) == 0 ? random.Next(said.Length) : random.Next(12)] = (byte)random.Next(256);
            if (random.Next(4) == 0)
                said = said[..random.Next(said.Length)];
            counts[Read(said).Length]++;
        }

        Assert.True(counts[0] > 1_000 && counts[7] > 1_000, string.Join(' ', counts));

        byte[][] Read(byte[] block)
        {
            var reader = new FrameReader(block, layout);
            var found = new List<byte[]>();
            while (reader.TryNext(out var frame))
            {
                Assert.InRange(frame.Length, 14, 0x3FFF);
                found.Add(frame.ToArray());
            }

            Assert.False(reader.TryNext(out _));
            return [.. found];
        }
    }

    private sealed class Bus : IDisposable
    {
        private readonly int _live = DotOS.Ipc.PageBuffer.Live;

        public Bus(bool isGigabit, byte[]? memory = null)
        {
            var pages = new HostMemory();
            Controller = new SimulatedXhci(pages);
            Xhci = new RunningXhci(Controller, pages);
            Chip = new SimulatedMicrochip(isGigabit, memory);
            Product = (ushort)(isGigabit ? 0x7800 : 0xEC00);
            Controller.PlugIn(1, Chip.Device);
        }

        public SimulatedXhci Controller { get; }

        public RunningXhci Xhci { get; }

        public SimulatedMicrochip Chip { get; }

        private ushort Product { get; }

        public Running Drive(ulong address = Given)
        {
            Assert.Equal(Status.Ok, TryDrive(address, out var driver));
            return driver!;
        }

        public Status TryDrive(ulong address, out Running? driver)
        {
            driver = null;
            Assert.Equal(Status.Ok, UsbLink.Open(new CopyingBus(new UsbInterfaceProxy(Xhci.Find($"usb:0424:{Product:x4}").Endpoint)), () => Xhci.Milliseconds, out var link));
            var status = MicrochipCard.Open(link!, Product, address, () => Chance, out var card);
            if (status == Status.Ok)
                driver = new Running(link!, card!, () => Xhci.Milliseconds);
            else
                link!.Close();
            return status;
        }

        public void Do(Action what)
        {
            Controller.Act(what);
            Controller.Stir();
        }

        public T Ask<T>(Func<T> what)
        {
            T answer = default!;
            Controller.Act(() => answer = what());
            return answer;
        }

        // With everything over, all memory is back: the bus's, the driver's and the client's.
        public void Dispose()
        {
            Xhci.Dispose();
            Assert.Equal(_live, DotOS.Ipc.PageBuffer.Live);
            Assert.Empty(Chip.Mistakes);
        }
    }

    private sealed class Running(UsbLink link, INetCard card, Func<ulong> milliseconds) : RunningUsbCard(link, card, milliseconds)
    {
        /// <summary>A frame each way.</summary>
        public void Exchange(Bus bus, int seed)
        {
            bus.Xhci.Until(() => Link.Item1, "a link");
            Client.GiveMemory(4);
            bus.Do(bus.Chip.Sent.Clear);
            Client.Send(Frame(200, seed));
            bus.Do(() => bus.Chip.Arrive(Frame(300, seed)));
            var got = new List<byte[]>();
            bus.Xhci.Until(() =>
            {
                got.AddRange(Client.Fetch());
                return got.Count > 0 && bus.Ask(() => bus.Chip.Sent.Count) > 0;
            }, "a frame each way");
            Assert.Equal([Frame(300, seed)], got);
            Assert.Equal([Frame(200, seed)], bus.Ask(() => bus.Chip.Sent.ToArray()));
        }

        /// <summary>Until frames flow again; some may be lost before that, or come late.</summary>
        public void Settle(Bus bus)
        {
            var mark = Frame(77, 99);
            var hasArrived = false;
            bus.Xhci.Until(() =>
            {
                Client.GiveMemory(4);
                Client.Send(mark);
                bus.Do(() => bus.Chip.Arrive(mark));
                Thread.Sleep(5);
                hasArrived |= Client.Fetch().Any(each => each.SequenceEqual(mark));
                return hasArrived && bus.Ask(() => bus.Chip.Sent.Any(each => each.SequenceEqual(mark)));
            }, "frames again");
            // What is still on its way.
            bus.Xhci.Until(() => Card.Unsent == 0 && bus.Ask(() => bus.Chip.Device.Endpoints[SimulatedMicrochip.In].ToSend.Count) == 0, "quiet");
            Thread.Sleep(50);
            Client.Fetch();
        }
    }
}
