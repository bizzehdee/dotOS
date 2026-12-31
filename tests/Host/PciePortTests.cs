using DotOS.Drivers;
using DotOS.Drivers.Pci;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>A hot-plug slot that the system deals with itself (#72), on a simulated port whose card, link, button and power the test holds.</summary>
public sealed class PciePortTests
{
    private const ulong Millisecond = 1_000_000;
    private const ulong Second = 1_000 * Millisecond;

    private readonly SimulatedPort _slot = new();
    private readonly List<string> _log = [];
    private readonly List<PortRequest> _requests = [];
    private ulong _now = 5 * Second;
    private PciePort? _port;

    private PciePort Open(bool interrupts = true) => _port = PciePort.Open(_slot, SimulatedPort.At, _now, _log.Add, interrupts);

    // As the driver does it: looks when the port asks to, and after each event.
    private void Run(ulong nanoseconds)
    {
        var end = _now + nanoseconds;
        while (true)
        {
            var request = _port!.Step(_now, out var wait);
            if (request != PortRequest.None)
                _requests.Add(request);
            if (_slot.HasEvent)
                continue;
            if (wait == 0 || _now + wait > end)
                break;
            _now += wait;
            _slot.Tick();
        }

        _now = end;
        if (nanoseconds >= 10 * Millisecond)
            _slot.Tick();
    }

    private PortRequest[] Requests()
    {
        var requests = _requests.ToArray();
        _requests.Clear();
        return requests;
    }

    private void OpenWithCard()
    {
        _slot.Insert();
        _slot.IsPowered = _slot.IsLinkUp = true;
        Open();
        Run(Second);
        Assert.Empty(Requests());
        Assert.True(_port!.IsOn);
    }

    [Fact]
    public void ACardFromBootStaysAsItIs()
    {
        OpenWithCard();
        Assert.True(_slot.IsPowered);
        Assert.Equal(0, _slot.PowerCuts);
        Assert.Equal(1, _slot.Indicator);
    }

    [Fact]
    public void ANewCardIsLookedAtOnceItsLinkHasSettled()
    {
        Open();
        Assert.False(_slot.IsPowered);
        Run(2 * Second);
        _slot.Insert();
        Run(50 * Millisecond);
        Assert.True(_slot.IsPowered);
        Assert.Empty(Requests());
        Run(2 * Second);
        Assert.Equal([PortRequest.Check], Requests());
        Assert.True(_port!.IsOn);
        Assert.Equal(1, _slot.Indicator);
    }

    [Fact]
    public void ACardWhoseLinkStaysDownIsLeftAloneUntilItChanges()
    {
        Open();
        Run(2 * Second);
        _slot.LinkComesUp = false;
        _slot.Insert();
        Run(5 * Second);
        Assert.Empty(Requests());
        Assert.False(_slot.IsPowered);
        Assert.Equal(["the card in the slot does not answer"], _log);
        _slot.LinkComesUp = true;
        Run(5 * Second);
        Assert.Empty(Requests());
        // The button asks to try again.
        _slot.Press();
        Run(5 * Second);
        Assert.Equal([PortRequest.Check], Requests());
    }

    /// <summary>#109: the card gets its power back and stays in use, whatever the port reports about its link; one that was taken out has gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ACardIsStillInUseAfterASleepIfItIsThere(bool isThere)
    {
        OpenWithCard();
        _slot.Forget();
        if (!isThere)
            _slot.Pull();
        _port!.Resume(_now, interrupts: true);
        Assert.True(_slot.IsPowered);
        Assert.True(_port.HasSettled);
        _port.Settle();
        Run(2 * Second);
        Assert.Equal(isThere ? [] : [PortRequest.Check], Requests());
        Assert.Equal((isThere, isThere, isThere ? 1 : 3), (_port.IsOn, _slot.IsPowered, _slot.Indicator));
    }

    [Fact]
    public void ACardThatIsPulledIsReportedAtOnceAndTheSlotLosesItsPower()
    {
        OpenWithCard();
        _slot.Pull();
        Run(1);
        Assert.Equal([PortRequest.Check], Requests());
        Assert.False(_slot.IsPowered);
        Assert.False(_port!.IsOn);
        Run(10 * Second);
        Assert.Empty(Requests());
    }

    [Fact]
    public void ACardSwappedBetweenTwoLooksIsTakenForAnother()
    {
        OpenWithCard();
        _slot.Pull();
        _slot.Insert();
        Run(1);
        Assert.Equal([PortRequest.Check], Requests());
        Assert.False(_slot.IsPowered);
        // It has a second without power, whatever is in it now.
        Run(Second - 2);
        Assert.False(_slot.IsPowered);
        Run(2 * Second);
        Assert.Equal([PortRequest.Check], Requests());
        Assert.True(_port!.IsOn);
    }

    [Fact]
    public void ALinkThatDropsForAMomentIsARemovalToo()
    {
        OpenWithCard();
        _slot.DropLink();
        Run(5 * Second);
        Assert.Equal([PortRequest.Check, PortRequest.Check], Requests());
        Assert.Equal(1, _slot.PowerCuts);
    }

    [Fact]
    public void TheButtonAsksForAnEjectionOnce()
    {
        OpenWithCard();
        _slot.Press();
        Run(Second);
        _slot.Press();
        Run(Second);
        Assert.Equal([PortRequest.Eject], Requests());
        Assert.Equal(2, _slot.Indicator);
        Assert.True(_slot.IsPowered);
        _port!.Ejected(_now);
        Run(10 * Second);
        Assert.False(_slot.IsPowered);
        Assert.Equal(3, _slot.Indicator);
        // It is still in the slot, and stays unused until somebody does something.
        Assert.Empty(Requests());
        _slot.Pull();
        Run(Second);
        _slot.Insert();
        Run(3 * Second);
        Assert.Equal([PortRequest.Check], Requests());
    }

    [Fact]
    public void ACardThatCannotBeLetGoStays()
    {
        OpenWithCard();
        _slot.Press();
        Run(Second);
        _port!.NotEjected(_now);
        Run(Second);
        Assert.True(_slot.IsPowered);
        Assert.Equal(1, _slot.Indicator);
        _slot.Press();
        Run(Second);
        Assert.Equal([PortRequest.Eject, PortRequest.Eject], Requests());
    }

    [Fact]
    public void ACardPulledDuringItsEjectionIsGone()
    {
        OpenWithCard();
        _slot.Press();
        Run(Second);
        _slot.Pull();
        Run(Second);
        Assert.Equal([PortRequest.Eject, PortRequest.Check], Requests());
        // Late answers change nothing, not even when another card is starting.
        _slot.Insert();
        Run(3 * Second);
        Assert.Equal([PortRequest.Check], Requests());
        _port!.NotEjected(_now);
        Assert.True(_port.IsOn);
        Assert.True(_slot.IsPowered);
    }

    [Fact]
    public void ACardThatBouncesOnItsWayInIsLookedAtOnce()
    {
        Open();
        Run(2 * Second);
        for (var i = 0; i < 20; i++)
        {
            _slot.Insert();
            Run(30 * Millisecond);
            _slot.Pull();
            Run(30 * Millisecond);
        }

        _slot.Insert();
        Run(5 * Second);
        Assert.Equal([PortRequest.Check], Requests());
        Assert.True(_port!.IsOn);
    }

    [Fact]
    public void ACardSwappedWhileItStartsGetsItsOwnTimeToSettle()
    {
        Open();
        Run(2 * Second);
        _slot.Insert();
        Run(50 * Millisecond);
        _slot.Pull();
        _slot.Insert();
        Run(60 * Millisecond);
        Assert.Empty(Requests());
        Run(100 * Millisecond);
        Assert.Equal([PortRequest.Check], Requests());
    }

    [Fact]
    public void ASlotWithoutPowerControlOrLinkReportsWorksToo()
    {
        _slot.HasPowerController = _slot.ReportsLink = false;
        _slot.IsPowered = true;
        Open();
        Run(Second);
        _slot.Insert();
        Run(3 * Second);
        Assert.Equal([PortRequest.Check], Requests());
        _slot.Pull();
        Run(Second);
        Assert.Equal([PortRequest.Check], Requests());
        Assert.Equal(0, _slot.PowerCuts);
    }

    [Fact]
    public void CommandsWaitForTheOneBefore()
    {
        _slot.IsSlow = true;
        OpenWithCard();
        _slot.Press();
        Run(Second);
        _port!.Ejected(_now);
        Run(Second);
        Assert.False(_slot.IsPowered);
        Assert.Equal(0, _slot.LostCommands);
        // A port that never says it is done gets the next one after a second.
        _slot.NeverDone = true;
        _slot.Pull();
        Run(2 * Second);
        _slot.Insert();
        Run(5 * Second);
        Assert.True(_port.IsOn);
        Assert.Equal(1, _slot.Indicator);
    }

    [Fact]
    public void APortThatIsGoneAsksForNothing()
    {
        OpenWithCard();
        _slot.HasVanished = true;
        Run(Second);
        Assert.Empty(Requests());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void OnlyHotPlugSlotsAreTaken(bool hasSlot, bool isHotPlug, bool expected)
    {
        _slot.HasSlot = hasSlot;
        _slot.IsHotPlug = isHotPlug;
        Assert.Equal(expected, PciePort.HasHotPlugSlot(_slot, SimulatedPort.At));
        Assert.False(PciePort.HasHotPlugSlot(_slot, 0));
    }

    /// <summary>Whatever happens, in whatever order: with a good card in it for a while the slot is in use, and without one it is not.</summary>
    [Fact]
    public void ItAlwaysEndsWhereTheSlotIs()
    {
        for (var seed = 0; seed < 500; seed++)
        {
            var random = new Random(seed);
            var slot = new PciePortTests();
            slot._slot.IsSlow = seed % 2 == 0;
            slot.Open();
            for (var i = 0; i < 60; i++)
                slot.Disturb(random);
            slot._slot.LinkComesUp = true;
            slot._slot.Pull();
            slot.Run(5 * Second);
            Assert.False(slot._port!.IsOn, $"seed {seed}: in use without a card");
            Assert.False(slot._slot.IsPowered, $"seed {seed}: powered without a card");
            slot.Requests();
            slot._slot.Insert();
            slot.Run(5 * Second);
            Assert.True(slot._port.IsOn && slot._slot.IsPowered, $"seed {seed}: a card is not in use");
            Assert.Equal([PortRequest.Check], slot.Requests());
        }
    }

    private void Disturb(Random random)
    {
        switch (random.Next(8))
        {
            case 0: _slot.Insert(); break;
            case 1: _slot.Pull(); break;
            case 2: _slot.Press(); break;
            case 3: _slot.DropLink(); break;
            case 4: _port!.Ejected(_now); break;
            case 5: _port!.NotEjected(_now); break;
            case 6: _slot.LinkComesUp = !_slot.LinkComesUp; break;
            default: Run((ulong)random.Next(1, 1500) * Millisecond); break;
        }
    }

    /// <summary>The port's PCI Express capability, as far as the driver uses it.</summary>
    private sealed class SimulatedPort : RegisterBlock
    {
        public const ulong At = 0x40;

        private const int ButtonPressed = 1 << 0;
        private const int PresenceChanged = 1 << 3;
        private const int CommandDone = 1 << 4;
        private const int LinkChanged = 1 << 8;

        private int _events;
        private int _control;
        private bool _hasCard;
        private bool _isBusy;

        public bool HasSlot { get; set; } = true;

        public bool IsHotPlug { get; set; } = true;

        public bool HasPowerController { get; set; } = true;

        public bool ReportsLink { get; set; } = true;

        public bool LinkComesUp { get; set; } = true;

        public bool IsPowered { get; set; }

        public bool IsLinkUp { get; set; }

        public bool HasVanished { get; set; }

        public override bool IsGone => HasVanished;

        /// <summary>Is done with a command only at the next <see cref="Tick"/>.</summary>
        public bool IsSlow { get; set; }

        public bool NeverDone { get; set; }

        public int PowerCuts { get; private set; }

        public int LostCommands { get; private set; }

        public int Indicator => _control >> 8 & 3;

        public bool HasEvent => !IsGone && _events != 0;

        public override ulong Length => 4096;

        public void Insert() => Change(true);

        /// <summary>The machine slept: no settings, no power, and events from everything starting again.</summary>
        public void Forget()
        {
            _control = 1 << 10;
            _isBusy = false;
            IsPowered = IsLinkUp = false;
            _events = LinkChanged | PresenceChanged;
        }


        public void Pull() => Change(false);

        public void Press() => _events |= ButtonPressed;

        public void DropLink()
        {
            if (IsLinkUp)
                _events |= LinkChanged;
        }

        public void Tick()
        {
            if (_isBusy && !NeverDone)
                _events |= CommandDone;
            _isBusy = false;
        }

        public override byte Read8(ulong offset) => throw new NotSupportedException();

        public override ushort Read16(ulong offset) => IsGone ? ushort.MaxValue : (offset - At) switch
        {
            0x02 => (ushort)(HasSlot ? 0x142 : 0x42),
            0x12 => (ushort)(ReportsLink && IsLinkUp ? 1 << 13 : 0),
            0x18 => (ushort)_control,
            0x1A => (ushort)(_events | (_hasCard ? 1 << 6 : 0)),
            _ => throw new ArgumentOutOfRangeException(nameof(offset)),
        };

        public override uint Read32(ulong offset) => (offset - At) switch
        {
            0x0C => ReportsLink ? 1u << 20 : 0,
            0x14 => 1u | (HasPowerController ? 2u : 0) | (IsHotPlug ? 1u << 6 : 0),
            _ => throw new ArgumentOutOfRangeException(nameof(offset)),
        };

        public override ulong Read64(ulong offset) => throw new NotSupportedException();

        public override void Write8(ulong offset, byte value) => throw new NotSupportedException();

        public override void Write16(ulong offset, ushort value)
        {
            if (IsGone)
                return;
            if (offset == At + 0x1A)
            {
                _events &= ~value;
                return;
            }

            Assert.Equal(At + 0x18, offset);
            if (_isBusy && !NeverDone)
            {
                LostCommands++;
                return;
            }

            _control = value;
            _isBusy = true;
            if (!IsSlow)
                Tick();
            if (!HasPowerController)
                return;
            var isPowered = (value & 1 << 10) == 0;
            if (IsPowered && !isPowered)
                PowerCuts++;
            IsPowered = isPowered;
            UpdateLink();
        }

        public override void Write32(ulong offset, uint value) => throw new NotSupportedException();

        public override void Write64(ulong offset, ulong value) => throw new NotSupportedException();

        private void Change(bool hasCard)
        {
            if (_hasCard == hasCard)
                return;
            _hasCard = hasCard;
            _events |= PresenceChanged;
            UpdateLink();
        }

        private void UpdateLink()
        {
            var isUp = _hasCard && IsPowered && LinkComesUp;
            if (isUp != IsLinkUp)
                _events |= LinkChanged;
            IsLinkUp = isUp;
        }
    }
}
