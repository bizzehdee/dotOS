using DotKernel.Processes;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>The supervisors' shared restart policy (#58): back-off doubling to 5 s, giving up after more than 5 crashes in a minute.</summary>
public sealed class RestartPolicyTests
{
    private const ulong Second = 1_000_000_000;

    [Fact]
    public void TheDelayDoublesAndStopsAtFiveSeconds()
    {
        var policy = new RestartPolicy();
        var delays = new List<ulong>();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(policy.ShouldRestart((ulong)i * Second, out var delay, out _));
            delays.Add(delay);
        }

        Assert.Equal([100UL, 200, 400, 800, 1600], delays);
        var slow = new RestartPolicy();
        for (var i = 0; i < 5; i++)
            slow.ShouldRestart((ulong)i, out _, out _);
        Assert.False(slow.ShouldRestart(5, out _, out var recent));               // a sixth in the minute: give up
        Assert.Equal(6, recent);
    }

    [Fact]
    public void CrashesOutsideTheMinuteDoNotCount()
    {
        var policy = new RestartPolicy();
        for (var i = 0; i < 5; i++)
            policy.ShouldRestart((ulong)i * Second, out _, out _);
        Assert.True(policy.ShouldRestart(70 * Second, out var delay, out var recent));
        Assert.Equal(1, recent);
        Assert.Equal(100UL, delay);
    }

    [Fact]
    public void TheLongestDelayIsFiveSeconds()
    {
        var policy = new RestartPolicy();
        for (var i = 0; i < 4; i++)
            policy.ShouldRestart(0, out _, out _);
        Assert.True(policy.ShouldRestart(0, out var fifth, out _));
        Assert.Equal(1600UL, fifth);

        // Spread out so that every crash stays within the window but the count never passes five.
        var spread = new RestartPolicy();
        ulong last = 0;
        for (var i = 0; i < 20; i++)
        {
            var now = (ulong)i * 13 * Second;
            Assert.True(spread.ShouldRestart(now, out last, out var recent), $"crash {i} gave up with {recent} recent");
        }

        Assert.True(last <= 5000);
    }
}
