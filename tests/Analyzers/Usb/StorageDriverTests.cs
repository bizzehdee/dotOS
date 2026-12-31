using DotOS.Abi;
using DotOS.Drivers.Block;
using DotOS.Drivers.Block.UsbStorage;
using DotOS.Drivers.Usb;
using DotOS.Drivers.Usb.Host;
using DotOS.Drivers.Usb.Xhci;
using DotOS.Interfaces;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;
using Fault = DotOS.Tests.Analyzers.Usb.StorageFault;

namespace DotOS.Tests.Analyzers.Usb;

/// <summary>The <c>usb-storage</c> driver (#84) with a simulated stick or card reader, on the real <c>xhci</c> driver and a simulated controller.</summary>
[Collection(BlockCollection.Name)]
public sealed class StorageDriverTests
{
    private const byte Write10 = 0x2A;
    private const byte Read10 = 0x28;
    private const byte Synchronize = 0x35;

    private static SimulatedStorage Stick(SimulatedMedium medium, uint speed = SimulatedUsbDevice.Super) => new(speed, new SimulatedUnit(medium, false));

    private static byte[] Filled(int bytes, byte value) => Enumerable.Repeat(value, bytes).ToArray();

    [Theory]
    [InlineData(SimulatedUsbDevice.Full, 512)]
    [InlineData(SimulatedUsbDevice.High, 512)]
    [InlineData(SimulatedUsbDevice.Super, 4096)]
    public void AStickIsReadWrittenAndFlushed(uint speed, int blockBytes)
    {
        var medium = new SimulatedMedium(1024, blockBytes);
        using var driver = new Running(Stick(medium, speed));
        var disk = driver.Disk();
        Assert.Equal((1024UL, blockBytes, 65536 / blockBytes, false), (disk.Blocks, disk.BlockBytes, (int)disk.MaxBlocks, disk.IsReadOnly));
        disk.CheckBasics();
        Assert.Equal(medium.Data, medium.Durable);
        Assert.Contains("unit 0: DOTK Test stick?", driver.Lines);
    }

    [Fact]
    public void OneThatIsProtectedOrKnowsLittleWorks()
    {
        var medium = new SimulatedMedium(64) { IsProtected = true };
        var stick = Stick(medium);
        stick.KnowsUnits = false;
        stick.Units[0].KnowsNoFlush = true;
        stick.Units[0].BusyFor = 3;
        using var driver = new Running(stick);
        var disk = driver.Disk();
        Assert.True(disk.IsReadOnly);
        Assert.Equal(Status.MissingRights, disk.Write(0, new byte[512]));
        medium.IsProtected = false;
        var other = Stick(new SimulatedMedium(64));
        other.Units[0].KnowsNoFlush = true;
        using var second = new Running(other);
        disk = second.Disk();
        Assert.Equal(Status.Ok, disk.Write(0, new byte[512]));
        Assert.Equal(Status.Ok, disk.Flush());
        Assert.Equal(Status.Ok, disk.Flush());
        Assert.Single(other.Commands, Synchronize);
        Assert.Single(second.Lines, "unit 0 cannot be told to write its cache");
    }

    /// <summary>What the short commands cannot say.</summary>
    [Theory]
    [InlineData(0xFFFF_FFFFUL)]
    [InlineData(0x1_0000_0000UL)]
    [InlineData(0x1_0000_0001UL)]
    [InlineData(0x3_0000_0000UL)]
    public void ALargeDiskIsUsedToItsEnd(ulong blocks)
    {
        var medium = new SimulatedMedium(256) { Claims = blocks };
        using var driver = new Running(Stick(medium));
        var disk = driver.Disk();
        Assert.Equal(blocks, disk.Blocks);
        for (var i = 1; i <= 4; i++)
        {
            Assert.Equal(Status.Ok, disk.Write(blocks - (ulong)i, Filled(512, (byte)i)));
            Assert.Equal(Filled(512, (byte)i), medium.Data[^(i * 512)..^((i - 1) * 512)]);
            Assert.Equal(Status.Ok, disk.Read(blocks - (ulong)i, 1, out var back));
            Assert.Equal(Filled(512, (byte)i), back);
        }
    }

    public static TheoryData<Fault> Faults => new(Enum.GetValues<Fault>());

    /// <summary>Once or twice is put right; for ever is an error, after which it still works.</summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public void ItRecoversFromWhateverGoesWrong(Fault fault)
    {
        var medium = new SimulatedMedium(256);
        var stick = Stick(medium);
        using var driver = new Running(stick);
        var disk = driver.Disk();
        var isHarmless = fault is Fault.None or Fault.HaltsStatus;
        for (var times = 1; times <= 3; times++)
        {
            foreach (var command in new[] { Write10, Read10 })
            {
                var left = times;
                stick.Fail = asked => asked == command && left-- > 0 ? fault : Fault.None;
                var data = Filled(4096, (byte)(times + 1));
                var status = disk.Write(8, data);
                if (command == Write10)
                {
                    Assert.Equal(times < 3 || isHarmless, status == Status.Ok);
                    stick.Fail = _ => Fault.None;
                    Assert.Equal(Status.Ok, disk.Write(8, data));
                }

                status = disk.Read(8, 8, out var back);
                if (command == Read10 && times == 3 && !isHarmless)
                {
                    Assert.NotEqual(Status.Ok, status);
                    stick.Fail = _ => Fault.None;
                    Assert.Equal(Status.Ok, disk.Read(8, 8, out back));
                }

                Assert.Equal(data, back);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneThatDoesNotAnswerIsGivenUpAndCanBePulledOut(bool isPulledOut)
    {
        var stick = Stick(new SimulatedMedium(64));
        using var driver = new Running(stick, milliseconds: isPulledOut ? 60_000 : 300);
        var disk = driver.Disk();
        driver.Do(() => stick.Hangs = true);
        var reading = Task.Run(() => disk.Read(0, 1, out _));
        if (isPulledOut)
        {
            driver.Until(() => stick.Commands.Contains(Read10));
            driver.Controller.PullOut(1);
            Assert.Equal(Status.DeviceRemoved, await reading);
            Assert.Equal(Status.DeviceRemoved, disk.Flush());
            return;
        }

        Assert.Equal(Status.TimedOut, await reading);
        driver.Do(() => stick.Hangs = false);
        Assert.Equal(Status.Ok, disk.Read(0, 1, out _));
    }

    /// <summary>Its server is stopped while it waits, as when it is ejected.</summary>
    [Fact]
    public async Task ADiskThatIsStoppedIsWaitedForNoLonger()
    {
        var stick = Stick(new SimulatedMedium(64));
        using var driver = new Running(stick, milliseconds: 60_000);
        var disk = driver.Disk();
        driver.Do(() => stick.Hangs = true);
        var reading = Task.Run(() => disk.Read(0, 1, out _));
        driver.Until(() => stick.Commands.Contains(Read10));
        disk.Requests.Stop();
        Assert.Equal(Status.DeviceRemoved, await reading);
    }

    [Fact]
    public void EveryCardInAReaderIsADiskThatComesAndGoes()
    {
        var card = new SimulatedMedium(128);
        var reader = new SimulatedStorage(SimulatedUsbDevice.High, new SimulatedUnit(null, true), new SimulatedUnit(card, true), new SimulatedUnit(null, true) { Kind = 5 });
        using var driver = new Running(reader);
        var first = driver.Disk();
        Assert.Contains("unit 2 is no disk", driver.Lines);
        Assert.Equal(1, driver.Controls.SlotOf(driver.Found[0]));
        Assert.Equal(Status.Ok, first.Write(0, Filled(512, 1)));

        var second = new SimulatedMedium(64, 4096);
        driver.Do(() => reader.Units[0].Change(second));
        var other = driver.Disk(2);
        Assert.Equal((64UL, 4096), (other.Blocks, other.BlockBytes));
        driver.Do(() => reader.Units[1].Change(null));
        driver.Until(() => driver.Gone.Contains(driver.Found[0]));
        Assert.Equal(Status.DeviceRemoved, first.Read(0, 1, out _));
        Assert.Equal(Status.Ok, other.Write(0, Filled(4096, 2)));

        // Ejected: left alone, until it is changed.
        disk(1).Requests.Stop();
        driver.Controls.PowerOff(driver.Found[1]);
        Assert.True(reader.Units[0].IsStopped);
        Thread.Sleep(2500);
        Assert.Equal((2, true), (driver.Found.Length, reader.Units[0].IsStopped));
        driver.Do(() => reader.Units[0].Change(new SimulatedMedium(32)));
        Assert.Equal(32UL, driver.Disk(3).Blocks);

        BlockClient disk(int index) => index == 1 ? other : first;
    }

    public static TheoryData<Fault, bool> LostNews => new() { { Fault.None, false }, { Fault.None, true }, { Fault.LosesStatus, false }, { Fault.WrongTag, false }, { Fault.LosesStatus, true } };

    /// <summary>The device says once that the medium was changed. Even when that is lost, a write that is tried again must not reach the new one.</summary>
    [Theory]
    [MemberData(nameof(LostNews))]
    public void NothingMeantForOneCardReachesTheNext(Fault fault, bool losesSense)
    {
        var card = new SimulatedMedium(64);
        var reader = new SimulatedStorage(SimulatedUsbDevice.High, new SimulatedUnit(card, true));
        using var driver = new Running(reader);
        for (var i = 0; i < 5; i++)
        {
            var disk = driver.Disk(i + 1);
            Assert.Equal(Status.Ok, disk.Write(0, Filled(512, 1)));
            var next = new SimulatedMedium(64);
            driver.Do(() =>
            {
                reader.Units[0].Change(next);
                var isFirst = true;
                reader.LosesSense = losesSense;
                reader.Fail = _ => isFirst && !(isFirst = false) ? fault : Fault.None;
            });
            Assert.Equal(Status.DeviceRemoved, disk.Write(0, Filled(512, 2)));
            Assert.Equal(Status.DeviceRemoved, disk.Write(1, Filled(512, 2)));
            Assert.All(next.Data, b => Assert.Equal(0, b));
        }
    }

    /// <summary>Against a model, while about one command in eight goes wrong.</summary>
    /// <summary>#234. With nothing to do its port sleeps, and wakes for the next request, which finds everything as it was.</summary>
    [Theory]
    [InlineData(SimulatedUsbDevice.Full)]
    [InlineData(SimulatedUsbDevice.High)]
    [InlineData(SimulatedUsbDevice.Super)]
    public void AStickSleepsWhileNothingUsesIt(uint speed)
    {
        using var driver = new Running(Stick(new SimulatedMedium(1024), speed));
        var disk = driver.Disk();
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(Status.Ok, disk.Write((ulong)i, Filled(512, (byte)i)));
            Assert.False(driver.Controller.IsAsleep(1));
            driver.SleepAfter(i);
            Assert.Equal(Status.Ok, disk.Read((ulong)i, 1, out var back));
            Assert.Equal(Filled(512, (byte)i), back);
        }

        Assert.Single(driver.BusLines, line => line == "port 1: sleeps while nothing uses it");
        Assert.Empty(driver.Gone);
    }

    [Fact]
    public async Task ARequestWhileItFallsAsleepWakesIt()
    {
        using var driver = new Running(Stick(new SimulatedMedium(1024)));
        var disk = driver.Disk();
        Assert.Equal(Status.Ok, disk.Write(5, Filled(512, 5)));
        Task<byte[]>? reading = null;
        driver.Controller.FallingAsleep = () => reading ??= Task.Run(() => disk.Read(5, 1, out var back) == Status.Ok ? back : []);
        driver.PassTime(UsbSleep.IdleMilliseconds);
        driver.Until(() => reading is not null);
        Assert.Equal(Filled(512, 5), await reading!);
    }

    [Theory]
    [InlineData(SimulatedUsbDevice.High)]
    [InlineData(SimulatedUsbDevice.Super)]
    public void OneThatDoesNotWakeIsBroughtUpAnew(uint speed)
    {
        using var driver = new Running(Stick(new SimulatedMedium(1024), speed));
        var disk = driver.Disk();
        driver.Controller.SleepManners = SleepManners.DoesNotWake;
        driver.SleepAfter(1);
        Assert.Equal(Status.DeviceRemoved, disk.Read(0, 1, out _));
        driver.Controller.SleepManners = SleepManners.Sleeps;
        driver.Until(() => driver.BusLines.Count(line => line.StartsWith("port 1: 46f4:0001", StringComparison.Ordinal)) == 2);
        Assert.Contains("port 1: the device is gone", driver.BusLines);
    }

    [Fact]
    public void OneThatStaysAwakeGoesOn()
    {
        using var driver = new Running(Stick(new SimulatedMedium(1024)));
        var disk = driver.Disk();
        driver.Controller.SleepManners = SleepManners.StaysAwake;
        driver.PassTime(UsbSleep.IdleMilliseconds);
        Thread.Sleep(300);
        Assert.Equal(Status.Ok, disk.Read(0, 1, out _));
        Assert.Equal(0, driver.Controller.Sleeps);
    }

    [Fact]
    public void OneThatIsPulledOutWhileItSleepsIsGone()
    {
        using var driver = new Running(Stick(new SimulatedMedium(1024)));
        var disk = driver.Disk();
        driver.SleepAfter(1);
        driver.Controller.PullOut(1);
        driver.Until(() => driver.BusLines.Contains("port 1: the device is gone"));
        Assert.Equal(Status.DeviceRemoved, disk.Read(0, 1, out _));
    }

    /// <summary>Its cards are asked about all the time.</summary>
    [Fact]
    public void ACardReaderStaysAwake()
    {
        using var driver = new Running(new SimulatedStorage(SimulatedUsbDevice.High, new SimulatedUnit(new SimulatedMedium(128), true)));
        driver.Disk();
        for (var i = 0; i < 4; i++)
        {
            driver.PassTime(UsbSleep.IdleMilliseconds / 3);
            Thread.Sleep(1100);
        }

        Assert.Equal(0, driver.Controller.Sleeps);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ItKeepsWhatItWasGiven(int seed)
    {
        var random = new Random(seed);
        var faults = Enum.GetValues<Fault>();
        var medium = new SimulatedMedium(512);
        var stick = Stick(medium, seed == 1 ? SimulatedUsbDevice.Full : SimulatedUsbDevice.Super);
        using var driver = new Running(stick);
        var disk = driver.Disk();
        var model = new byte?[512 * 512];
        Array.Fill(model, (byte)0);
        stick.Fail = _ => random.Next(8) == 0 ? faults[random.Next(faults.Length)] : Fault.None;
        var worked = 0;
        for (var i = 0; i < 600; i++)
        {
            var count = random.Next(1, 129);
            var block = random.Next(512 - count + 1);
            var bytes = count * 512;
            if (random.Next(2) == 0)
            {
                var data = new byte[bytes];
                random.NextBytes(data);
                var isDone = disk.Write((ulong)block, data) == Status.Ok;
                worked += isDone ? 1 : 0;
                for (var at = 0; at < bytes; at++)
                    model[(block * 512) + at] = isDone ? data[at] : null;
            }
            else if (disk.Read((ulong)block, (uint)count, out var back) == Status.Ok)
            {
                worked++;
                for (var at = 0; at < bytes; at++)
                    Assert.True(model[(block * 512) + at] is not { } known || known == back[at], $"byte {at} of block {block} in step {i}");
            }
        }

        Assert.InRange(worked, 500, 600);
    }

    [Theory]
    [InlineData(false, SimulatedUsbDevice.High)]
    [InlineData(true, SimulatedUsbDevice.Super)]
    public void ADiskGoesOnAfterTheMachineSlept(bool isRemovable, uint speed)
    {
        var medium = Formatted(1);
        using var driver = new Running(new SimulatedStorage(speed, new SimulatedUnit(medium, isRemovable)));
        var disk = driver.Disk();
        for (var i = 1; i <= 4; i++)
        {
            driver.Sleep();
            Assert.Equal(Status.Ok, disk.Write(300, Filled(512, (byte)i)));
            Assert.Equal(Status.Ok, disk.Read(300, 1, out var back));
            Assert.Equal(Filled(512, (byte)i), back);
        }

        Assert.Single(driver.Found);
        Assert.Empty(driver.Gone);
        Assert.Equal(4, driver.BusLines.Count(line => line == "port 1: the device is back"));
    }

    /// <summary>The reader and its size are the same, and only what is on the card tells.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void NothingIsWrittenToAMediumThatWasSwappedMeanwhile(bool isRemovable, bool hasGuids)
    {
        var (first, second) = (Formatted(1, hasGuids), Formatted(2, hasGuids));
        var storage = new SimulatedStorage(SimulatedUsbDevice.Super, new SimulatedUnit(first, isRemovable));
        using var driver = new Running(storage);
        var disk = driver.Disk();
        var before = second.Data.ToArray();
        driver.Sleep(() =>
        {
            storage.Units[0].Change(second);
            storage.Units[0].Attention = (6, isRemovable ? (byte)0x28 : (byte)0x29);
        });
        Assert.Equal(Status.DeviceRemoved, disk.Write(300, Filled(512, 9)));
        Assert.Equal(before, second.Data);
        driver.Until(() => driver.Gone.Length == 1);
        disk = driver.Disk(2);
        Assert.Equal(Status.Ok, disk.Write(300, Filled(512, 7)));
        Assert.Equal(Filled(512, 7), second.Data[(300 * 512)..(301 * 512)]);
    }

    [Fact]
    public void ACardThatWasTakenOutMeanwhileIsGone()
    {
        var storage = new SimulatedStorage(SimulatedUsbDevice.Super, new SimulatedUnit(Formatted(1), true));
        using var driver = new Running(storage);
        var disk = driver.Disk();
        driver.Sleep(() => storage.Units[0].Change(null));
        Assert.Equal(Status.DeviceRemoved, disk.Read(0, 1, out _));
        driver.Until(() => driver.Gone.Length == 1);
    }

    // One partition, and what tells it from others is only at its start.
    private static SimulatedMedium Formatted(byte serial, bool hasGuids = false)
    {
        var medium = new SimulatedMedium(1024);
        (medium.Data[446 + 4], medium.Data[446 + 8], medium.Data[446 + 12], medium.Data[510], medium.Data[511]) = (0x0C, 100, 200, 0x55, 0xAA);
        medium.Data[100 * 512 + 67] = serial;
        if (!hasGuids)
            return medium;
        // What old systems see is one partition that covers everything, from the table on.
        (medium.Data[446 + 4], medium.Data[446 + 8]) = (0xEE, 1);
        "EFI PART"u8.CopyTo(medium.Data.AsSpan(512));
        (medium.Data[512 + 72], medium.Data[512 + 80], medium.Data[512 + 84]) = (2, 128, 128);
        // The second entry.
        (medium.Data[1024 + 128], medium.Data[1024 + 128 + 32]) = (1, 100);
        return medium;
    }

    /// <summary>The driver at work for one device, as <c>DiskControllerDriver</c> has it work.</summary>
    private sealed class Running : IDisposable
    {
        private readonly SimulatedStorage _storage;
        private readonly RunningXhci _bus;
        private readonly UsbLink _link;
        private readonly Thread _finder;
        private readonly List<string> _lines = [];
        private readonly List<IDisk> _found = [];
        private readonly List<IDisk> _gone = [];
        private Exception? _failure;

        public Running(SimulatedStorage storage, int milliseconds = 10_000)
        {
            _storage = storage;
            var memory = new HostMemory();
            Controller = new SimulatedXhci(memory);
            _bus = new RunningXhci(Controller, memory);
            Controller.PlugIn(1, storage.Device);
            Assert.Equal(Status.Ok, UsbLink.Open(new CopyingBus(new UsbInterfaceProxy(_bus.Find("usb-class:08:06:50").Endpoint)), () => (ulong)Environment.TickCount64, out var link));
            _link = link!;
            Assert.Equal(Status.Ok, UsbDiskController.Open(_link, line =>
            {
                lock (_lines)
                    _lines.Add(line);
            }, milliseconds, out var controller));
            Controls = controller!;
            _finder = new Thread(Find);
            _finder.Start();
        }

        public SimulatedXhci Controller { get; }

        public UsbDiskController Controls { get; }

        public string[] Lines => Copy(_lines);

        public IDisk[] Found => Copy(_found);

        public IDisk[] Gone => Copy(_gone);

        /// <summary>The <paramref name="which"/>th that was found, once it is.</summary>
        public BlockClient Disk(int which = 1)
        {
            Until(() => Found.Length >= which);
            return new BlockClient(Found[which - 1]);
        }

        public void Until(Func<bool> condition) => _bus.Until(() => _failure is null ? condition() : throw _failure, string.Join("; ", Lines));

        /// <summary>The machine sleeps, as Device has it done: the disk's driver first, and last again.</summary>
        public void Sleep(Action? meanwhile = null)
        {
            Controls.Suspend();
            _bus.Sleep(meanwhile);
            Controls.Resume();
        }

        /// <summary>What the bus's driver said.</summary>
        public string[] BusLines => _bus.Lines;

        public void PassTime(ulong milliseconds)
        {
            _bus.Skipped += milliseconds;
            _bus.Wake();
        }

        /// <summary>Lets it be idle for long enough, and sees it sleep for the <paramref name="time"/>th time.</summary>
        public void SleepAfter(int time)
        {
            PassTime(UsbSleep.IdleMilliseconds);
            Until(() => Controller.Sleeps == time);
        }

        public void Do(Action what)
        {
            Controller.Act(what);
            Controller.Stir();
        }

        public void Dispose()
        {
            Controls.Cancel();
            _finder.Join();
            Controls.Stop(surprise: false);
            _bus.Dispose();
            Assert.Null(_failure);
            Assert.Empty(_storage.Mistakes);
        }

        private static T[] Copy<T>(List<T> list)
        {
            lock (list)
                return [.. list];
        }

        private void Find()
        {
            try
            {
                var gone = new List<IDisk>();
                var found = new List<IDisk>();
                for (var status = Controls.FindDisks(found); status == Status.Ok; status = Controls.WaitForChanges(gone, found))
                {
                    lock (_gone)
                        _gone.AddRange(gone);
                    lock (_found)
                        _found.AddRange(found);
                    gone.Clear();
                    found.Clear();
                }
            }
            catch (Exception e)
            {
                _failure = e;
            }
        }
    }
}
