using DotKernel.Abi;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DkLibrary.Tests;

/// <summary>The service called through its generated proxy and dispatcher, over the host IPC layer.</summary>
public sealed class GreeterTests
{
    [Fact]
    public void GreetsThroughTheGeneratedProxy()
    {
        var endpoint = HostIpc.Serve(new GreeterDispatcher(new Greeter()));
        var greeter = new GreeterProxy(endpoint);

        Assert.Equal(Status.Ok, greeter.Greet("Ada", out var greeting));
        Assert.Equal("hello, Ada", greeting);
        Assert.Equal(Status.InvalidArgument, greeter.Greet("", out _));
        Assert.Equal(Status.Ok, greeter.Calls(out var calls));
        Assert.Equal(2UL, calls);
    }

    [Fact]
    public void AStoppedServerGivesPeerDied()
    {
        var endpoint = HostIpc.Serve(new GreeterDispatcher(new Greeter()));
        HostIpc.Stop(endpoint);
        Assert.Equal(Status.PeerDied, new GreeterProxy(endpoint).Greet("Ada", out _));
    }
}
