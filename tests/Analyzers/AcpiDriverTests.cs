using DotKernel.Abi;
using DotKernel.Drivers.Acpi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>What the ACPI drivers (#67) make of the firmware's answers, good, missing and nonsensical.</summary>
public sealed class AcpiDriverTests
{
    private const ulong Second = 1_000_000_000;
    private const uint Changed = 0x80;
    private const uint InformationChanged = 0x81;

    private readonly FakeFirmware _firmware = new();

    // ---- Buttons ------------------------------------------------------------------------------------------------------

    [Fact]
    public void AButtonCountsPressesAndNotWakes()
    {
        var button = new Button(1, ButtonKind.Power, null);
        button.Notified(Changed);
        button.Notified(2);
        button.Notified(Changed);
        Assert.Equal(WatchedDevice.Never, button.Refresh());
        Assert.Equal(Status.Ok, button.Read(out var kind, out var presses, out var isClosed));
        Assert.Equal((ButtonKind.Power, 2u, false), (kind, presses, isClosed));
    }

    [Fact]
    public void WhoWatchesHearsOfChangesAndOfNothingElse()
    {
        var button = new Button(1, ButtonKind.Power, null);
        var lid = new Button(2, ButtonKind.Lid, _firmware);
        var heard = Notification.Create(out _);
        Assert.Equal(Status.Ok, button.Watch(heard.ForSignalling(out _)));
        button.Notified(2);
        Assert.Equal(Status.WouldBlock, heard.Poll(out _));
        button.Notified(Changed);
        Assert.Equal(Status.Ok, heard.Poll(out _));

        Assert.Equal(Status.Ok, lid.Watch(heard.ForSignalling(out _)));
        _firmware[AcpiValue.LidOpen] = 1;
        lid.Refresh();
        Assert.Equal(Status.Ok, heard.Poll(out _));
        lid.Refresh();
        Assert.Equal(Status.WouldBlock, heard.Poll(out _));
        _firmware[AcpiValue.LidOpen] = 0;
        lid.Refresh();
        Assert.Equal(Status.Ok, heard.Poll(out _));
    }

    [Fact]
    public void ALidIsReadAndItsChangesCounted()
    {
        var lid = new Button(1, ButtonKind.Lid, _firmware);
        Assert.Equal(Status.WouldBlock, lid.Read(out _, out _, out _));
        foreach (var open in new ulong[] { 1, 1, 0, 0, ulong.MaxValue })
        {
            _firmware[AcpiValue.LidOpen] = open;
            lid.Notified(Changed);
            lid.Refresh();
        }

        Assert.Equal(Status.Ok, lid.Read(out _, out var presses, out var isClosed));
        Assert.Equal((2u, false), (presses, isClosed));
        // What was read last stays while the ACPI subsystem is away.
        _firmware.Answer = Status.PeerDied;
        Assert.Equal(Second, lid.Refresh());
        Assert.Equal(Status.Ok, lid.Read(out _, out _, out _));
    }

    // ---- The adapter --------------------------------------------------------------------------------------------------

    [Fact]
    public void AnAdapterIsOnlineOrNot()
    {
        var adapter = new AcAdapter(1, _firmware);
        _firmware.Answer = Status.WouldBlock;
        Assert.Equal(Second, adapter.Refresh());
        Assert.Equal(Status.WouldBlock, adapter.Read(out _));
        _firmware.Answer = Status.Ok;
        _firmware[AcpiValue.AcOnline] = 1;
        Assert.True(adapter.Refresh() > Second);
        Assert.Equal((Status.Ok, true), (adapter.Read(out var isOnline), isOnline));
        _firmware[AcpiValue.AcOnline] = 0;
        adapter.Refresh();
        Assert.Equal((Status.Ok, false), (adapter.Read(out isOnline), isOnline));
    }

    // ---- Batteries ----------------------------------------------------------------------------------------------------

    [Fact]
    public void ABatteryIsReadAndDescribedAgainOnlyWhenToldTo()
    {
        var battery = new Battery(1, _firmware);
        Assert.Equal(Status.WouldBlock, battery.Read(out _, out _, out _, out _));
        _firmware[AcpiValue.Status] = 0x1F;
        _firmware.Battery = (0xFFFF_FF01, 12_000, 40_000, 11_400);
        battery.Refresh();
        battery.Notified(Changed);
        battery.Refresh();
        Assert.Equal(1, _firmware.Described);
        Assert.Equal(Status.Ok, battery.Read(out var state, out var charge, out var rate, out var voltage));
        // Bits that mean nothing to us are dropped.
        Assert.Equal((BatteryState.Discharging, 40_000u, 12_000u, 11_400u), (state, charge, rate, voltage));
        Assert.Equal(Status.Ok, battery.Describe(out var isInAmperes, out var design, out var full, out var warning, out var low, out var cycles, out var model,
            out var type, out var maker));
        Assert.Equal((false, 60_000u, 50_000u, 5_000u, 2_000u, 37u, "Model", "LION", "Maker"), (isInAmperes, design, full, warning, low, cycles, model, type, maker));
        battery.Notified(InformationChanged);
        battery.Refresh();
        Assert.Equal(2, _firmware.Described);
    }

    [Fact]
    public void ABatteryCanLeaveAndComeBack()
    {
        var battery = new Battery(1, _firmware);
        _firmware[AcpiValue.Status] = 0x0F;
        battery.Refresh();
        Assert.Equal(Status.NotFound, battery.Read(out _, out _, out _, out _));
        Assert.Equal(Status.NotFound, battery.Describe(out _, out _, out _, out _, out _, out _, out _, out _, out _));
        Assert.Equal(0, _firmware.Described);
        for (var i = 1; i <= 2; i++)
        {
            _firmware[AcpiValue.Status] = 0x1F;
            battery.Refresh();
            Assert.Equal(Status.Ok, battery.Read(out _, out _, out _, out _));
            // It may be another one.
            Assert.Equal(i, _firmware.Described);
            _firmware[AcpiValue.Status] = 0x0F;
            battery.Refresh();
        }

        // While the ACPI subsystem starts again, the battery has not gone, and its description is asked for again.
        _firmware[AcpiValue.Status] = 0x1F;
        battery.Refresh();
        _firmware.Answer = Status.PeerDied;
        Assert.Equal(Second, battery.Refresh());
        Assert.Equal(Status.Ok, battery.Read(out _, out _, out _, out _));
    }

    // ---- Thermal zones ------------------------------------------------------------------------------------------------

    private void SetLimits()
    {
        _firmware[AcpiValue.PassiveLimit] = 3632;
        _firmware[AcpiValue.HotLimit] = 3682;
        _firmware[AcpiValue.CriticalLimit] = 3732;
        _firmware[AcpiValue.FanLimit, 0] = 3532;
        _firmware[AcpiValue.FanLimit, 1] = 3232;
    }

    [Theory]
    [InlineData(3182, ThermalState.Normal, "", 0)]
    [InlineData(3232, ThermalState.Normal, "1", 1)]
    [InlineData(3531, ThermalState.Normal, "1", 1)]
    [InlineData(3532, ThermalState.Normal, "01", 2)]
    [InlineData(3632, ThermalState.Passive, "01", 2)]
    [InlineData(3682, ThermalState.Hot, "01", 2)]
    [InlineData(3800, ThermalState.Critical, "01", 2)]
    // Not a temperature, so everything runs.
    [InlineData(0, ThermalState.Unknown, "01", 2)]
    [InlineData(2231, ThermalState.Unknown, "01", 2)]
    [InlineData(4733, ThermalState.Unknown, "01", 2)]
    [InlineData(ulong.MaxValue, ThermalState.Unknown, "01", 2)]
    public void TheFansOfEachReachedLevelRun(ulong temperature, ThermalState expected, string running, byte levels)
    {
        SetLimits();
        _firmware[AcpiValue.Temperature] = temperature;
        var zone = new ThermalZone(1, _firmware);
        Assert.Equal(Status.WouldBlock, zone.Read(out _, out _, out _, out _, out _, out _));
        zone.Refresh();
        Assert.Equal(Status.Ok, zone.Read(out var state, out _, out var passive, out var hot, out var critical, out var on));
        Assert.Equal((expected, levels, 3632u, 3682u, 3732u), (state, on, passive, hot, critical));
        Assert.Equal([0, 1], _firmware.Fans.Keys.Order().ToArray());
        Assert.Equal(running, string.Concat(_firmware.Fans.Where(fan => fan.Value).Select(fan => fan.Key).Order()));
    }

    [Fact]
    public void FansRunWhenTheFirmwaresCodeFailsAndStopAgain()
    {
        SetLimits();
        _firmware[AcpiValue.Temperature] = 3000;
        var zone = new ThermalZone(1, _firmware);
        foreach (var broken in new[] { AcpiValue.Temperature, AcpiValue.FanLimit })
        {
            _firmware.Broken.Add(broken);
            zone.Refresh();
            Assert.All(_firmware.Fans.Values, Assert.True);
            _firmware.Broken.Clear();
            zone.Refresh();
            Assert.All(_firmware.Fans.Values, Assert.False);
        }
    }

    [Fact]
    public void ARestartOfTheAcpiSubsystemIsNoFailureOfTheSensor()
    {
        SetLimits();
        _firmware[AcpiValue.Temperature] = 3000;
        var zone = new ThermalZone(1, _firmware);
        zone.Refresh();
        _firmware.Fans.Clear();
        _firmware.Answer = Status.PeerDied;
        Assert.Equal(Second, zone.Refresh());
        _firmware.Answer = Status.WouldBlock;
        Assert.Equal(Second, zone.Refresh());
        Assert.Equal(Status.Ok, zone.Read(out var state, out _, out _, out _, out _, out _));
        Assert.Equal(ThermalState.Normal, state);
        _firmware.Answer = Status.Ok;
        zone.Refresh();
        Assert.Equal(2, _firmware.Fans.Count);
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(0UL, 10)]
    [InlineData(1UL, 1)]
    [InlineData(300UL, 30)]
    [InlineData(ulong.MaxValue, 60)]
    public void TheFirmwaresPeriodIsKeptWithinLimits(ulong? tenths, ulong seconds)
    {
        _firmware[AcpiValue.Temperature] = 3000;
        if (tenths is { } value)
            _firmware[AcpiValue.PollPeriod] = value;
        Assert.Equal(seconds * Second, new ThermalZone(1, _firmware).Refresh());
    }
}
