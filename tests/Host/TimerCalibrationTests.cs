using DotKernel.Hal.X64;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed class TimerCalibrationTests
{
    [Theory]
    [InlineData(100UL, 250UL, 24, 150UL)]
    [InlineData(0xFF_FFF0UL, 0x10UL, 24, 0x20UL)]                 // the 24-bit PM timer wrapped
    [InlineData(0xFFFF_FFF0UL, 0x10UL, 32, 0x20UL)]               // a 32-bit counter wrapped
    [InlineData(0xFFFF_FFFF_FFFF_FFF0UL, 0x10UL, 64, 0x20UL)]     // a 64-bit counter wrapped
    public void ADeltaSurvivesOneWrapOfTheCountersWidth(ulong start, ulong end, int bits, ulong expected)
    {
        Assert.Equal(expected, TimerCalibration.Delta(start, end, bits));
    }

    [Fact]
    public void TheHpetFrequencyComesFromItsPeriodInFemtoseconds()
    {
        Assert.Equal(100_000_000UL, TimerCalibration.HpetFrequency(10_000_000));       // QEMU
        Assert.Equal(14_318_179UL, TimerCalibration.HpetFrequency(69_841_279));        // a common chipset, rounded down
    }

    [Fact]
    public void APitWindowIsCountedAtThePitsInputClockAndCappedAtSixteenBits()
    {
        Assert.Equal((ushort)23_864, TimerCalibration.PitCount(20_000_000));
        Assert.Equal(TimerCalibration.PitMaximumCount, TimerCalibration.PitCount(100_000_000));
    }

    [Fact]
    public void ACounterCalibratedAgainstThePitGetsItsFrequency()
    {
        // A 62.5 MHz LAPIC timer over the PIT's 20 ms window: 23864 PIT counts take 20.0001 ms.
        var window = TimerCalibration.PitCount(20_000_000);
        var lapic = 62_500_000UL * window / TimerCalibration.PitFrequency;

        var frequency = TimerCalibration.Frequency(lapic, window, TimerCalibration.PitFrequency);

        Assert.InRange(frequency, 62_499_000UL, 62_500_000UL);
    }

    [Theory]
    [InlineData(71_591UL, 3_579_545UL)]        // 20 ms of the PM timer
    [InlineData(2_000_000UL, 100_000_000UL)]   // 20 ms of QEMU's HPET
    public void AFastTscOverALongWindowDoesNotOverflow(ulong referenceDelta, ulong referenceFrequency)
    {
        // A 5 GHz TSC over a whole second of reference: the delta times the reference frequency is far
        // beyond 64 bits.
        var tscDelta = 5_000_000_000UL * (referenceDelta * 50) / referenceFrequency;

        var frequency = TimerCalibration.Frequency(tscDelta, referenceDelta * 50, referenceFrequency);

        Assert.InRange(frequency, 4_999_999_000UL, 5_000_000_000UL);
    }
}
