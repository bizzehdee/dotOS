using DotOS.DeviceSubsystem;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>#109: a driver sleeps before those whose devices it uses, and each once, however they are entangled.</summary>
public sealed class SleepOrderTests
{
    // The number of each driver that the one at its place is below; -1 for none.
    [Theory]
    [InlineData(new int[0], new int[0])]
    [InlineData(new[] { -1, -1 }, new[] { 0, 1 })]
    [InlineData(new[] { -1, 0, 1, 1, 0 }, new[] { 2, 3, 1, 4, 0 })]
    [InlineData(new[] { 3, 0, -1, 2 }, new[] { 1, 0, 3, 2 })]
    [InlineData(new[] { 1, 0, 0 }, new[] { 2, 0, 1 })]
    public void ThoseBelowComeFirst(int[] above, int[] expected) =>
        Assert.Equal(expected, SleepOrder.ChildrenFirst(above.Length, (one, other) => IsBelow(above, one, other)));

    private static bool IsBelow(int[] above, int one, int other)
    {
        var at = above[one];
        for (var hops = 0; at >= 0 && hops < above.Length; hops++)
        {
            if (at == other)
                return true;
            at = above[at];
        }

        return false;
    }
}
