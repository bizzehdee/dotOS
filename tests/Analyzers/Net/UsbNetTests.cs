using DotKernel.Abi;
using DotKernel.Drivers.Net;
using DotKernel.Drivers.Net.UsbNet;
using DotKernel.Drivers.Usb;
using DotKernel.Interfaces;
using DotKernel.Sdk.Testing;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.Analyzers.Usb;
using Xunit;

namespace DotKernel.Tests.Analyzers.Net;

/// <summary>The usb-net driver (#87) with simulated adapters, on the real <c>xhci</c> driver and a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class UsbNetTests
{
    private const string Ecm = "usb-class:02:06:00";
    private const string Ncm = "usb-class:02:0d:00";

    private static byte[] Frame(int length, int seed) => NetClient.Frame(length, seed);

    public static TheoryData<uint, BlockRules?> Adapters => new()
    {
        { SimulatedUsbDevice.Full, null },
        { SimulatedUsbDevice.High, null },
        { SimulatedUsbDevice.Super, null },
        { SimulatedUsbDevice.High, new BlockRules() },
        { SimulatedUsbDevice.High, new BlockRules(MostIn: 2048, MostOut: 2048) },
        { SimulatedUsbDevice.High, new BlockRules(MostIn: 131072, MostOut: 131072, Divisor: 32, Remainder: 2, TableAlignment: 64, IsTableFirst: true) },
        { SimulatedUsbDevice.Super, new BlockRules(MostIn: 5000, MostOut: 5000, Divisor: 2048, Remainder: 14, MostFrames: 1, HasCrc: true) },
        { SimulatedUsbDevice.Super, new BlockRules(MostIn: 65536, MostOut: 8192, Divisor: 1, MostFrames: 3, FramesInTable: 2) },
        { SimulatedUsbDevice.Full, new BlockRules(Divisor: 0x40, TableAlignment: 16, IsTableFirst: true, FramesInTable: 3, HasCrc: true) },
    };

    [Theory]
    [MemberData(nameof(Adapters))]
    public void FramesAreTheSameOnBothSides(uint speed, BlockRules? blocks)
    {
        using var bus = new Bus();
        var adapter = new SimulatedUsbNet(speed, blocks);
        bus.PlugIn(adapter);
        // The control and the data interface are one, and it is not the maker's own configuration.
        using var driver = bus.Drive(blocks is null ? Ecm : Ncm);
        Assert.Single(bus.Xhci.Reported);
        Assert.Equal((SimulatedUsbNet.Address, 1500, NetOffloads.None), (driver.Card.Address, driver.Card.Mtu, driver.Card.Offloads));
        var random = new Random(87);
        for (var round = 0; round < 12; round++)
        {
            // Those that fill whole packets are the ones that need more to be seen to end.
            var frames = Enumerable.Range(0, random.Next(1, 60)).Select(_ => Frame(random.Next(4) == 0 ? 64 * random.Next(1, 24) : random.Next(60, 1515), random.Next())).ToArray();
            driver.Client.GiveMemory(8);
            foreach (var part in frames.Chunk(30))
                driver.Client.Send(part);
            bus.Do(() => adapter.Arrive(frames));
            var got = new List<byte[]>();
            bus.Xhci.Until(() =>
            {
                got.AddRange(driver.Client.Fetch());
                driver.Client.GiveMemory(8);
                return got.Count >= frames.Length && bus.Ask(() => adapter.Sent.Count) >= frames.Length;
            }, "every frame");
            Assert.Equal(frames, got);
            Assert.Equal(frames, bus.Ask(() => adapter.Sent.ToArray()));
            bus.Do(adapter.Sent.Clear);
        }

        Assert.Equal(0x0E, adapter.Filter);
        Assert.Equal((0UL, 0UL, 1), (driver.Session.Dropped, driver.Session.Refused, adapter.Resets));
        Assert.Empty(adapter.Mistakes);
        Assert.Empty(driver.Lines);
    }

    [Theory]
    [InlineData("AABBCCDDEEFF", 0xFFEEDDCCBBAAUL)]
    [InlineData("aabbccddeeff", 0xFFEEDDCCBBAAUL)]
    [InlineData("000000000000", null)]
    [InlineData("01BBCCDDEEFF", null)]
    [InlineData("AABBCCDDEEF", null)]
    [InlineData("AABBCCDDEEFG", null)]
    [InlineData("AABBCCDDEEF\u0141", null)]
    public void AnAddressHasToBeOne(string said, ulong? expected)
    {
        using var bus = new Bus();
        bus.PlugIn(new SimulatedUsbNet(SimulatedUsbDevice.High, address: said));
        var status = bus.TryDrive(Ecm, out var driver);
        using (driver)
            Assert.Equal((expected is null ? Status.InvalidArgument : Status.Ok, expected), (status, driver?.Card.Address));
    }

    [Theory]
    [InlineData(1000, 986)]
    [InlineData(9014, 1500)]
    [InlineData(81, null)]
    public void TheMtuIsWhatBothCan(int mostFrame, int? expected)
    {
        using var bus = new Bus();
        bus.PlugIn(new SimulatedUsbNet(SimulatedUsbDevice.High, mostFrame: mostFrame));
        var status = bus.TryDrive(Ecm, out var driver);
        using (driver)
            Assert.Equal((expected is null ? Status.NotImplemented : Status.Ok, expected), (status, driver?.Card.Mtu));
    }

    [Theory]
    [InlineData(2047, 16384)]
    [InlineData(16384, 1500)]
    public void BlocksThatAreTooSmallAreRefused(int mostIn, int mostOut)
    {
        using var bus = new Bus();
        bus.PlugIn(new SimulatedUsbNet(SimulatedUsbDevice.High, new BlockRules(MostIn: mostIn, MostOut: mostOut)));
        Assert.Equal(Status.NotImplemented, bus.TryDrive(Ncm, out _));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(64)]
    public void TheLinkIsFollowed(int noticePacket)
    {
        using var bus = new Bus();
        var adapter = new SimulatedUsbNet(SimulatedUsbDevice.High, noticePacket: noticePacket);
        bus.PlugIn(adapter);
        using var driver = bus.Drive(Ecm);
        bus.Xhci.Until(() => driver.Link == (true, 100_000_000UL), "the first link");
        bus.Do(() => adapter.IsUp = false);
        bus.Do(adapter.Tell);
        for (var i = 0; i < 5; i++)
        {
            bus.Xhci.Until(() => driver.Link == (false, 0UL), "no link");
            // Nobody gets it, and its memory comes back.
            driver.Client.Send(Frame(100, i));
            bus.Xhci.Until(() => driver.Session.NextEnded(out _, out _, out var memory) == Status.Ok && Close(memory), "the frame's memory");
            bus.Do(() => (adapter.IsUp, adapter.BitsPerSecond) = (true, 1_000_000_000));
            bus.Do(adapter.Tell);
            bus.Xhci.Until(() => driver.Link == (true, 1_000_000_000UL), "a link");
            bus.Do(() => adapter.IsUp = false);
            bus.Do(adapter.Tell);
        }

        Assert.Empty(adapter.Sent);

        static bool Close(DotKernel.Ipc.MemoryObject memory)
        {
            NetBatch.Open(memory, 1, out _)!.Close();
            return true;
        }
    }

    /// <summary>One that never tells of its link has one, and one that cannot filter is used all the same.</summary>
    [Fact]
    public void OneThatCanLittleIsUsed()
    {
        using var bus = new Bus();
        var adapter = new SimulatedUsbNet(SimulatedUsbDevice.High) { IsQuiet = true, RefusesFilter = true };
        bus.PlugIn(adapter);
        using var driver = bus.Drive(Ecm);
        bus.Xhci.Until(() => driver.Link == (true, 0UL), "a link");
        driver.Exchange(bus, adapter, 1);
        // Its notices go wrong for good: frames go on.
        for (var i = 0; i < 5; i++)
            bus.Do(() => adapter.Device.Endpoints[SimulatedUsbNet.Notice].IsHalted = true);
        driver.Exchange(bus, adapter, 2);
        Assert.Empty(driver.Lines);
    }

    [Theory]
    [InlineData(SimulatedUsbNet.In, true, false)]
    [InlineData(SimulatedUsbNet.In, false, true)]
    [InlineData(SimulatedUsbNet.Out, true, true)]
    [InlineData(SimulatedUsbNet.Out, false, false)]
    public void AfterAnErrorItGoesOn(byte endpoint, bool isHalted, bool hasBlocks)
    {
        using var bus = new Bus();
        var adapter = new SimulatedUsbNet(SimulatedUsbDevice.High, hasBlocks ? new BlockRules() : null);
        bus.PlugIn(adapter);
        using var driver = bus.Drive(hasBlocks ? Ncm : Ecm);
        for (var i = 1; i < 4; i++)
        {
            driver.Exchange(bus, adapter, i);
            bus.Do(() => _ = isHalted ? adapter.Device.Endpoints[endpoint].IsHalted = true : adapter.Device.Endpoints[endpoint].FailsOnce = true);
            driver.Client.Send(Frame(100, i));
            bus.Do(() => adapter.Arrive(Frame(100, i)));
            var resets = i + 1;
            bus.Xhci.Until(() => bus.Ask(() => adapter.Resets) == resets, "a reset");
            // The pause between two of them.
            bus.Xhci.Skipped += 2_000;
            driver.Settle(bus, adapter);
        }

        // Only the first is told of.
        Assert.Equal(["the card broke its rules; starting it again"], driver.Lines);
        Assert.Empty(adapter.Mistakes);
    }

    [Fact]
    public void OneThatDoesNotSendIsStartedAgain()
    {
        using var bus = new Bus();
        var adapter = new SimulatedUsbNet(SimulatedUsbDevice.High);
        bus.PlugIn(adapter);
        using var driver = bus.Drive(Ecm);
        driver.Exchange(bus, adapter, 1);
        bus.Do(() => adapter.Device.Endpoints[SimulatedUsbNet.Out].IsSilent = true);
        driver.Client.Send(Frame(100, 1));
        bus.Xhci.Until(() => driver.Card.Unsent == 1, "a frame on its way");
        bus.Xhci.Skipped += 6_000;
        bus.Xhci.Until(() => bus.Ask(() => adapter.Resets) == 2, "a reset");
        bus.Do(() => adapter.Device.Endpoints[SimulatedUsbNet.Out].IsSilent = false);
        driver.Settle(bus, adapter);
        driver.Exchange(bus, adapter, 2);
        Assert.Equal(["the card does not send; starting it again"], driver.Lines);
    }

    [Fact]
    public void ANewDriverGoesOnWhereAnotherWasKilled()
    {
        using var bus = new Bus();
        var adapter = new SimulatedUsbNet(SimulatedUsbDevice.High, new BlockRules());
        bus.PlugIn(adapter);
        for (var i = 0; i < 5; i++)
        {
            using var driver = bus.Drive(Ncm);
            for (var more = 0; more <= i; more++)
                driver.Exchange(bus, adapter, more);
        }

        Assert.Empty(adapter.Mistakes);
    }

    [Fact]
    public void OneThatIsPulledOutEndsTheWorker()
    {
        using var bus = new Bus();
        bus.PlugIn(new SimulatedUsbNet(SimulatedUsbDevice.High));
        using var driver = bus.Drive(Ecm);
        bus.Controller.PullOut(1);
        bus.Xhci.Until(() => driver.HasEnded);
    }

    /// <summary>The driver may turn its data interface on and off, and nothing else of how the device is set up.</summary>
    [Fact]
    public void OnlyItsOwnSettingIsTheDrivers()
    {
        using var bus = new Bus();
        bus.PlugIn(new SimulatedUsbNet(SimulatedUsbDevice.High));
        var client = bus.Xhci.Client(Ecm);
        foreach (var (setup, expected) in new (ulong, Status)[]
        {
            (0x0001_0001_0B01, Status.Ok), (0x0001_0000_0B01, Status.Ok), (0x0001_0002_0B01, Status.MissingRights), (0x0000_0001_0B01, Status.MissingRights), (0x0000_0000_0B01, Status.MissingRights),
            (0x0002_0001_0B01, Status.MissingRights), (0x0000_0002_0900, Status.MissingRights), (0x0001_0001_0B00, Status.MissingRights), (0x0001_0001_0301, Status.MissingRights),
        })
        {
            Assert.Equal(expected, client.Ask(setup, [], out _));
            if (expected == Status.Ok)
                Assert.Equal(Status.Ok, client.Next().Result);
        }
    }

    /// <summary>Whatever a device sends, no frame is outside of its block, and it comes to an end.</summary>
    [Fact]
    public void NoLieGetsThrough()
    {
        var random = new Random(871);
        var whole = 0;
        var wrong = 0;
        foreach (var rules in (BlockRules[])[new BlockRules(), new BlockRules(IsTableFirst: true, FramesInTable: 2), new BlockRules(HasCrc: true, Divisor: 32, Remainder: 5)])
        {
            var frames = Enumerable.Range(0, 7).Select(i => Frame(random.Next(14, 300), i)).ToArray();
            var good = new SimulatedUsbNet(SimulatedUsbDevice.High, rules).Block(frames);
            Assert.Equal(frames, Read(good));
            for (var i = 0; i < 60_000; i++)
            {
                var said = good.ToArray();
                for (var changes = random.Next(1, 6); changes > 0; changes--)
                    said[random.Next(3) == 0 ? random.Next(said.Length) : random.Next(24)] = (byte)random.Next(256);
                if (random.Next(4) == 0)
                    said = said[..random.Next(said.Length)];
                if (Read(said) is { } got)
                {
                    whole++;
                    Assert.InRange(got.Length, 0, 1024);
                }
                else
                {
                    wrong++;
                }
            }
        }

        Assert.True(whole > 1_000 && wrong > 1_000, $"{whole}, {wrong}");

        // A table that leads to itself.
        var circle = new SimulatedUsbNet(SimulatedUsbDevice.High, new BlockRules()).Block([Frame(60, 1)]);
        (circle[circle[10] + 6], circle[circle[10] + 7]) = (circle[10], circle[11]);
        Assert.Null(Read(circle));

        static byte[][]? Read(byte[] block)
        {
            var reader = new BlockReader(block);
            var found = new List<byte[]>();
            while (reader.TryNext(out var at, out var length))
            {
                Assert.InRange(length, 14, 65535);
                found.Add(block[at..(at + length)]);
            }

            return reader.IsWrong ? null : [.. found];
        }
    }

    private sealed class Bus : IDisposable
    {
        private readonly int _live = DotKernel.Ipc.PageBuffer.Live;

        public Bus()
        {
            var memory = new HostMemory();
            Controller = new SimulatedXhci(memory);
            Xhci = new RunningXhci(Controller, memory);
        }

        public SimulatedXhci Controller { get; }

        public RunningXhci Xhci { get; }

        public void PlugIn(SimulatedUsbNet adapter) => Controller.PlugIn(1, adapter.Device);

        public Running Drive(string key)
        {
            Assert.Equal(Status.Ok, TryDrive(key, out var driver));
            return driver!;
        }

        public Status TryDrive(string key, out Running? driver)
        {
            driver = null;
            Assert.Equal(Status.Ok, UsbLink.Open(new CopyingBus(new UsbInterfaceProxy(Xhci.Find(key).Endpoint)), () => Xhci.Milliseconds, out var link));
            var status = UsbNetCard.Open(link!, out var card);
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
            Assert.Equal(_live, DotKernel.Ipc.PageBuffer.Live);
        }
    }

    /// <summary>The driver at work for one adapter, on a thread of its own, and its client.</summary>
    private sealed class Running : IDisposable
    {
        private readonly UsbLink _link;
        private readonly NetWorker _worker;
        private readonly Thread _thread;
        private readonly List<string> _lines = [];
        private Exception? _failure;

        public Running(UsbLink link, UsbNetCard card, Func<ulong> milliseconds)
        {
            _link = link;
            Card = card;
            Session = new NetSession(card.Address, card.Mtu, card.Offloads, link.Nudge);
            Client = new NetClient(Session, ownsMemory: false);
            _worker = new NetWorker(card, Session, wait => link.Wait(wait < 20 ? wait : 20) == Status.Ok, true, milliseconds, line =>
            {
                lock (_lines)
                    _lines.Add(line);
            });
            _thread = new Thread(() =>
            {
                try
                {
                    _worker.Run();
                }
                catch (Exception e)
                {
                    _failure = e;
                }
            });
            _thread.Start();
        }

        public UsbNetCard Card { get; }

        public NetSession Session { get; }

        public NetClient Client { get; }

        public bool HasEnded => !_thread.IsAlive;

        public (bool, ulong) Link => Session.GetLink(out var isUp, out var speed) == Status.Ok ? (isUp, speed) : default;

        public string[] Lines
        {
            get
            {
                lock (_lines)
                    return [.. _lines];
            }
        }

        /// <summary>A frame each way.</summary>
        public void Exchange(Bus bus, SimulatedUsbNet adapter, int seed)
        {
            Client.GiveMemory(4);
            bus.Do(adapter.Sent.Clear);
            Client.Send(Frame(200, seed));
            bus.Do(() => adapter.Arrive(Frame(300, seed)));
            var got = new List<byte[]>();
            bus.Xhci.Until(() =>
            {
                got.AddRange(Client.Fetch());
                return got.Count > 0 && bus.Ask(() => adapter.Sent.Count) > 0;
            }, "a frame each way");
            Assert.Equal([Frame(300, seed)], got);
            Assert.Equal([Frame(200, seed)], bus.Ask(() => adapter.Sent.ToArray()));
        }

        /// <summary>Until frames flow again; some may be lost before that, or come late.</summary>
        public void Settle(Bus bus, SimulatedUsbNet adapter)
        {
            var mark = Frame(77, 99);
            var hasArrived = false;
            bus.Xhci.Until(() =>
            {
                Client.GiveMemory(4);
                Client.Send(mark);
                bus.Do(() => adapter.Arrive(mark));
                Thread.Sleep(5);
                hasArrived |= Client.Fetch().Any(each => each.SequenceEqual(mark));
                return hasArrived && bus.Ask(() => adapter.Sent.Any(each => each.SequenceEqual(mark)));
            }, "frames again");
            // What is still on its way.
            bus.Xhci.Until(() => Card.Unsent == 0 && bus.Ask(() => adapter.Device.Endpoints[SimulatedUsbNet.In].ToSend.Count) == 0, "quiet");
            Thread.Sleep(50);
            Client.Fetch();
        }

        public void Dispose()
        {
            _worker.Stop();
            _link.Cancel();
            _thread.Join();
            Client.Dispose();
            _link.Close();
            Assert.Null(_failure);
        }
    }
}
