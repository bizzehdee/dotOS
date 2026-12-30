using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.NetworkSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Network;

/// <summary>The secret that the lasting IPv6 addresses are made of is made once and then kept (#88).</summary>
public sealed class AddressSecretTests
{
    private const string Kept = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

    [Fact]
    public void TheOneThatIsKeptCounts()
    {
        var config = new Config { Value = Kept };
        var secret = Fresh();
        AddressSecret.Settle(config, secret);
        Assert.Equal(StackBench.Secret, secret);
        Assert.Equal(0, config.Sets);
    }

    [Fact]
    public void OneThatIsReadFromTheDiskLaterCountsToo()
    {
        var config = new Config { ComesLater = Kept };
        var secret = Fresh();
        AddressSecret.Settle(config, secret);
        Assert.Equal(StackBench.Secret, secret);
        Assert.Equal(0, config.Sets);
    }

    [Theory]
    [InlineData("")]
    [InlineData("00")]
    [InlineData("zz0102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f")]
    [InlineData(Kept + "00")]
    public void WithoutAGoodOneANewOneIsKept(string value)
    {
        var config = new Config { Value = value, CanWatch = false };
        var secret = Fresh();
        AddressSecret.Settle(config, secret);
        Assert.Equal(Fresh(), secret);
        Assert.Equal(1, config.Sets);

        var next = new byte[AddressSecret.Bytes];
        AddressSecret.Settle(config, next);
        Assert.Equal(secret, next);
        Assert.Equal(1, config.Sets);
    }

    [Fact]
    public void WithoutConfigTheRandomOneIsUsed()
    {
        var secret = Fresh();
        AddressSecret.Settle(null, secret);
        Assert.Equal(Fresh(), secret);
    }

    private static byte[] Fresh() => [.. Enumerable.Range(0, AddressSecret.Bytes).Select(i => (byte)(0xF7 - (i * 5)))];

    private sealed class Config : IConfig
    {
        public Status IsLoaded(out bool isLoaded)
        {
            isLoaded = true;
            return Status.Ok;
        }

        public string Value { get; set; } = string.Empty;

        /// <summary>What is there once somebody watches.</summary>
        public string? ComesLater { get; init; }

        public bool CanWatch { get; init; } = true;

        public int Sets { get; private set; }

        public Status Get(string key, out string value)
        {
            value = Value;
            return Status.Ok;
        }

        public Status Set(string key, string value)
        {
            Sets++;
            Value = value;
            return Status.Ok;
        }

        public Status Watch(Notification ready)
        {
            if (!CanWatch)
                return Status.QuotaExceeded;
            if (ComesLater != null)
                Value = ComesLater;
            ready.Signal(1);
            return Status.Ok;
        }

        public Status Section(string name, string schema, out Endpoint section)
        {
            section = default;
            return Status.MissingRights;
        }

        public Status SetFor(string section, string key, string value) => Status.MissingRights;

        public Status GetFor(string section, string key, out string value)
        {
            value = string.Empty;
            return Status.MissingRights;
        }

        public Status Finish(Notification done) => Status.MissingRights;
    }
}
