using DotKernel.Hal.Time;
using Xunit;

namespace DotKernel.Tests.Host;

public sealed class TimeConversionTests
{
    [Theory]
    [InlineData(1_000_000UL)]           // a 1 MHz timebase
    [InlineData(3_579_545UL)]           // the ACPI PM timer
    [InlineData(14_318_180UL)]          // a typical HPET
    [InlineData(62_500_000UL)]          // arm64 virt's generic timer
    [InlineData(1_000_000_000UL)]       // a 1 GHz TSC
    [InlineData(5_000_000_000UL)]       // a 5 GHz TSC
    public void CountsBecomeNanosecondsExactlyRoundedDownWithoutOverflow(ulong frequency)
    {
        foreach (var counts in new ulong[] { 0UL, 1, frequency - 1, frequency, frequency * 3 + 7, ulong.MaxValue / 2, ulong.MaxValue })
        {
            var exact = (UInt128)counts * TimeConversion.NanosecondsPerSecond / frequency;
            if (exact > ulong.MaxValue)
                continue;
            Assert.Equal((ulong)exact, TimeConversion.ToNanoseconds(counts, frequency));
        }
    }

    [Theory]
    [InlineData(1_000_000UL)]
    [InlineData(3_579_545UL)]
    [InlineData(14_318_180UL)]
    [InlineData(1_000_000_000UL)]
    [InlineData(5_000_000_000UL)]
    public void NanosecondsBecomeCountsRoundedUp(ulong frequency)
    {
        foreach (var nanoseconds in new ulong[] { 0UL, 1, 999, 10_000_000, 1_000_000_000, 123_456_789_012 })
        {
            var product = (UInt128)nanoseconds * frequency;
            var exact = (product + TimeConversion.NanosecondsPerSecond - 1) / TimeConversion.NanosecondsPerSecond;
            Assert.Equal((ulong)exact, TimeConversion.ToCounts(nanoseconds, frequency));
        }
    }

    [Fact]
    public void ATenMillisecondTickIsAtLeastTheWholePeriod()
    {
        Assert.Equal(35_796UL, TimeConversion.ToCounts(10_000_000, 3_579_545));
        Assert.Equal(1UL, TimeConversion.ToCounts(1, 1_000_000));
    }
}
