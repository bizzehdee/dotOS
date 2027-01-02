using Xunit;

namespace DkGuiApp.Tests;

public sealed class CounterTests
{
    [Fact]
    public void CountsAndSaysSo()
    {
        var counter = new Counter();
        Assert.Equal("Nothing counted yet", counter.Text);
        counter.Count();
        Assert.Equal("Counted once", counter.Text);
        counter.Count();
        Assert.Equal((2, "Counted 2 times"), (counter.Value, counter.Text));
    }

    [Fact]
    public void StartsAgain()
    {
        var counter = new Counter();
        counter.Count();
        counter.StartAgain();
        Assert.Equal(0, counter.Value);
    }
}
