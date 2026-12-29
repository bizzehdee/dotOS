using DotKernel.Abi;
using DotKernel.Api;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// The app surroundings DotKernel.Sdk.Testing gives host tests (#126): Name's ownership rules hold between apps of one
/// system, systems are apart, WhoAmI answers, ungranted services are NotFound, and a disposed app's calls give PeerDied.
/// </summary>
public sealed class HostApiTests
{
    private static readonly Endpoint Service = new(0x77);

    [Fact]
    public void AnAppHearsThatTheMachineStops()
    {
        using var api = HostApi.Start("closing-app");
        Assert.Equal(Status.Ok, NativeApi.Closing(out var closing));
        Assert.Equal(Status.TimedOut, closing.Wait(1_000_000, out _));
        api.StopMachine();
        Assert.Equal(Status.Ok, closing.Wait(out var bits));
        Assert.Equal(1ul, bits);
    }

    /// <summary>A bit that two roles share would give whoever has one the other too, without a word.</summary>
    [Fact]
    public void EachRoleIsABitOfItsOwn()
    {
        var roles = typeof(ServiceRoles).GetFields().Where(field => field.IsLiteral).Select(field => (ulong)field.GetRawConstantValue()!).ToArray();
        Assert.True(roles.Length > 10);
        Assert.All(roles, role => Assert.Equal(1, System.Numerics.BitOperations.PopCount(role)));
        Assert.Equal(roles.Length, roles.Distinct().Count());
    }

    [Fact]
    public void ANameBelongsToTheAppThatRegisteredIt()
    {
        using var first = HostApi.Start("first");
        using var second = first.StartAnother("second");
        Assert.Equal(Status.Ok, Names.Register("example.service", Service));
        Assert.Equal(Status.InvalidArgument, Names.Register("not a name", Service));

        second.Use();
        Assert.Equal(Status.Ok, NativeApi.WhoAmI(out var name));
        Assert.Equal("second", name);
        Assert.Equal(Status.Ok, Names.Lookup("example.service", out var found));
        Assert.Equal(Service.Handle, found.Handle);
        Assert.Equal(Status.AlreadyExists, Names.Register("example.service", new Endpoint(0x78)));
        Assert.Equal(Status.MissingRights, Names.Unregister("example.service"));

        first.Use();
        Assert.Equal(Status.Ok, Names.Unregister("example.service"));
        Assert.Equal(Status.NotFound, Names.Lookup("example.service", out _));
    }

    [Fact]
    public async Task TestsRunningAtOnceEachHaveTheirOwnSystem()
    {
        using var ready = new Barrier(2);
        async Task<Status> One(string app) => await Task.Run(() =>
        {
            using var api = HostApi.Start(app);
            var status = Names.Register("example.shared", Service);
            ready.SignalAndWait(TestContext.Current.CancellationToken);
            return NativeApi.WhoAmI(out var name) == Status.Ok && name == app ? status : Status.InvalidArgument;
        });

        Assert.Equal([Status.Ok, Status.Ok], await Task.WhenAll(One("a"), One("b")));
    }

    [Fact]
    public void ServicesAreThereOnlyWhenGranted()
    {
        using var app = HostApi.Start("app");
        Assert.Equal(Status.NotFound, NativeApi.Time(out var time));
        Assert.Null(time);
        app.Grant(NativeApi.TimeHandle, Service);
        Assert.Equal(Status.Ok, NativeApi.Time(out time));
        Assert.NotNull(time);
        Assert.Equal(Status.NotFound, NativeApi.Console(out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => app.Grant(NativeApi.NameHandle, Service));
    }

    [Fact]
    public void ADisposedAppsCallsEndAsADeadServers()
    {
        var app = HostApi.Start("app");
        app.Dispose();
        Assert.Equal(Status.PeerDied, Names.Lookup("example.service", out _));
        Assert.Equal(Status.PeerDied, NativeApi.WhoAmI(out _));
    }
}
