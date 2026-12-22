using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DkApp.Tests;

/// <summary>The service without a VM: HostApi serves Name and the Native API, HostIpc the app's own dispatcher.</summary>
public sealed class GreeterServiceTests
{
    [Fact]
    public void ARegisteredGreeterIsFoundAndCalledByAnotherApp()
    {
        using var app = HostApi.Start("DkApp");
        Assert.Equal(Status.NotFound, GreeterService.Ask("a", out _));

        Assert.Equal(Status.Ok, GreeterService.Publish(HostIpc.Serve(new GreeterDispatcher(new GreeterService()))));

        using var other = app.StartAnother("other");
        other.Use();
        Assert.Equal(Status.Ok, GreeterService.Ask("a", out var greeting));
        Assert.Equal("hello, a", greeting);
        Assert.Equal(Status.MissingRights, Names.Unregister(GreeterService.ServiceName));
    }

    [Fact]
    public void TheAppKnowsItsName()
    {
        using var app = HostApi.Start("DkApp");
        Assert.True(NativeApi.IsAvailable);
        Assert.Equal(Status.Ok, NativeApi.WhoAmI(out var name));
        Assert.Equal("DkApp", name);
    }
}
