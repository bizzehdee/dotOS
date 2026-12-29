using DotKernel.Interfaces;
using DotKernel.NetworkSubsystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.Network;

/// <summary>Which addresses are this machine, the local network and the internet (#91).</summary>
public sealed class ReachTests
{
    [Theory]
    [InlineData("127.0.0.1", AppAccess.Machine)]
    [InlineData("127.9.9.9", AppAccess.Machine)]
    [InlineData("::1", AppAccess.Machine)]
    [InlineData("0.0.0.0", AppAccess.Machine)]
    [InlineData("::", AppAccess.Machine)]
    [InlineData("192.0.2.10", AppAccess.Machine)]           // its own on the cable
    [InlineData("192.0.2.20", AppAccess.Local)]             // on the cable, though it is none of the private ones
    [InlineData("192.0.2.255", AppAccess.Local)]
    [InlineData("10.0.0.1", AppAccess.Local)]
    [InlineData("172.16.0.1", AppAccess.Local)]
    [InlineData("172.31.255.255", AppAccess.Local)]
    [InlineData("172.32.0.1", AppAccess.Internet)]
    [InlineData("172.15.0.1", AppAccess.Internet)]
    [InlineData("192.168.1.1", AppAccess.Local)]
    [InlineData("192.169.1.1", AppAccess.Internet)]
    [InlineData("169.254.1.1", AppAccess.Local)]
    [InlineData("100.64.0.1", AppAccess.Local)]
    [InlineData("100.127.0.1", AppAccess.Local)]
    [InlineData("100.128.0.1", AppAccess.Internet)]
    [InlineData("255.255.255.255", AppAccess.Local)]
    [InlineData("0.1.2.3", AppAccess.Local)]
    [InlineData("224.0.0.251", AppAccess.Local)]
    [InlineData("239.255.255.250", AppAccess.Local)]
    [InlineData("224.0.1.1", AppAccess.Internet)]
    [InlineData("8.8.8.8", AppAccess.Internet)]
    [InlineData("fe80::1", AppAccess.Local)]
    [InlineData("fec0::1", AppAccess.Local)]
    [InlineData("fc00::1", AppAccess.Local)]
    [InlineData("fdff::1", AppAccess.Local)]
    [InlineData("ff02::fb", AppAccess.Local)]
    [InlineData("ff08::1", AppAccess.Local)]
    [InlineData("ff0e::1", AppAccess.Internet)]
    [InlineData("2606:4700::1", AppAccess.Internet)]
    // An address in another's clothes.
    [InlineData("64:ff9b::c0a8:101", AppAccess.Local)]      // 192.168.1.1
    [InlineData("64:ff9b::7f00:1", AppAccess.Local)]        // 127.0.0.1, of whoever takes it out
    [InlineData("64:ff9b::808:808", AppAccess.Internet)]
    [InlineData("64:ff9b:1::808:808", AppAccess.Local)]
    [InlineData("2002:c0a8:101::1", AppAccess.Local)]
    [InlineData("2002:808:808::1", AppAccess.Internet)]
    [InlineData("::c0a8:101", AppAccess.Local)]
    public void EachAddressIsInOneOfThem(string text, AppAccess expected)
    {
        var bench = new StackBench();
        Assert.True(AddressText.TryRead(text, out var high, out var low));
        Assert.Equal(expected, Reach.Of(new IpAddress(high, low), bench.Stack));
    }

    [Fact]
    public void ARouterIsLocalWhateverItsAddress()
    {
        var bench = new StackBench();
        Assert.True(AddressText.TryRead("8.8.4.4", out var high, out var low));
        Assert.True(bench.Stack.Routes.TryAdd(new Route(default, bench.Stack.Interfaces[^1], new IpAddress(high, low))));
        Assert.Equal(AppAccess.Local, Reach.Of(new IpAddress(high, low), bench.Stack));
        Assert.Equal(AppAccess.Internet, Reach.Of(new IpAddress(high, low + 1), bench.Stack));
    }
}
