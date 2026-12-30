using DotOS.Abi;
using DotOS.ShellCommands;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using Xunit;

namespace DotOS.Tests.Analyzers.Network;

/// <summary>The program <c>ping</c> (#88, #228), against a network that the test plays.</summary>
[Collection(BlockCollection.Name)]
public sealed class PingCommandTests
{
    private readonly List<string> _lines = [];
    private readonly AppNetworkTests.PlayedApp _network = new();

    [Fact]
    public void ItSaysWhatCameOfEach()
    {
        using var api = Start();
        _network.Pings = new([(PingResult.Answered, 1_234_567), (PingResult.TimedOut, 0), (PingResult.Unreachable, 0), (PingResult.Answered, 50_000)]);
        Assert.Equal(
        [
            "answer from 10.0.2.2 after 1.23 ms", "no answer in 2 s", "somebody on the way says that it cannot be reached", "answer from 10.0.2.2 after 0.05 ms", "2 of 4 answered",
        ], Ping(true, "10.0.2.2"));
        Assert.Equal("10.0.2.2", _network.Pinged);
    }

    [Fact]
    public void ItFindsTheAddressOfAName()
    {
        using var api = Start();
        _network.Pings = new(Enumerable.Repeat((PingResult.Answered, 1_000_000UL), 4));
        _network.Addresses = ["2001:db8::7", "10.0.2.2"];
        var lines = Ping(true, "example");
        Assert.Equal(("example is 2001:db8::7", "4 of 4 answered"), (lines[0], lines[^1]));
        Assert.Equal("2001:db8::7", _network.Pinged);
        _network.Addresses = [];
        _network.Result = LookupResult.NoAddress;
        Assert.Equal(["example has no address"], Ping(false, "example"));
        _network.Result = LookupResult.NoAnswer;
        Assert.Equal(["no server for names has answered"], Ping(false, "example"));
        _network.Result = LookupResult.NoServer;
        Assert.Equal(["no network has named a server for names"], Ping(false, "example"));
        _network.LookupAnswer = Status.InvalidArgument;
        Assert.Equal(["a_ is neither a name nor an address"], Ping(false, "a_"));
        _network.LookupAnswer = Status.PeerDied;
        Assert.Equal(["the search for the name failed: status 9"], Ping(false, "example"));
    }

    [Fact]
    public void ItSaysWhyItCannot()
    {
        using (Start())
        {
            _network.PingAnswer = Status.NotFound;
            Assert.Equal(["there is no way to 2001:db8::1"], Ping(false, "2001:db8::1"));
            _network.PingAnswer = Status.PeerDied;
            Assert.Equal(["ping failed: status 9"], Ping(false, "2001:db8::1"));
            _network.PingAnswer = Status.MissingRights;
            Assert.StartsWith("it may not use that part of the network", Assert.Single(Ping(false, "2001:db8::1")));
            Assert.StartsWith("usage: ping", Assert.Single(Ping(false)));
            Assert.StartsWith("usage: ping", Assert.Single(Ping(false, "a", "b")));
        }

        // The owner lets it reach something, but not that: it does not even try.
        _network.PingAnswer = Status.Ok;
        using (Start(AppAccess.Local))
        {
            Assert.StartsWith("it may not use that part of the network", Assert.Single(Ping(false, "192.0.2.1")));
            Assert.StartsWith("it may not use that part of the network", Assert.Single(Ping(false, "127.0.0.1")));
        }

        using var none = HostApi.Start("ping");
        Assert.Equal(["there is no network"], Ping(false, "::1"));
    }

    private HostApi Start(AppAccess reaches = AppAccess.Machine | AppAccess.Local | AppAccess.Internet)
    {
        var api = HostApi.Start("ping");
        api.GrantNetwork(HostIpc.Serve(new AppNetworkDispatcher(_network)), reaches);
        return api;
    }

    private List<string> Ping(bool isAnswered, params string[] words)
    {
        _lines.Clear();
        Assert.Equal(isAnswered, PingMachine.Run(words, _lines.Add));
        return [.. _lines];
    }
}
