using DotKernel.Abi;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DkSubsystem.Tests;

/// <summary>The service called through its generated proxy, by clients with badges of their own.</summary>
public sealed class CounterServiceTests
{
    [Fact]
    public void EachClientHasItsOwnCounter()
    {
        var endpoint = HostIpc.Serve(new CounterDispatcher(new CounterService()));
        var first = new CounterProxy(HostIpc.WithBadge(endpoint, 1));
        var second = new CounterProxy(HostIpc.WithBadge(endpoint, 2));
        Assert.Equal(Status.Ok, first.Add(2, out _));
        Assert.Equal(Status.Ok, first.Add(3, out var total));
        Assert.Equal(5UL, total);
        Assert.Equal(Status.Ok, second.Add(7, out total));
        Assert.Equal(7UL, total);
    }

    [Fact]
    public void RefusesAnUnknownCallerAndTooManyClients()
    {
        var endpoint = HostIpc.Serve(new CounterDispatcher(new CounterService()));
        Assert.Equal(Status.MissingRights, new CounterProxy(HostIpc.WithBadge(endpoint, 0)).Add(1, out _));
        for (ulong badge = 1; badge <= CounterService.MaxClients; badge++)
            Assert.Equal(Status.Ok, new CounterProxy(HostIpc.WithBadge(endpoint, badge)).Add(1, out _));
        Assert.Equal(Status.QuotaExceeded, new CounterProxy(HostIpc.WithBadge(endpoint, 1000)).Add(1, out _));
        Assert.Equal(Status.Ok, new CounterProxy(HostIpc.WithBadge(endpoint, 1)).Add(1, out _));
    }
}
