using DotOS.ApiNative;
using DotOS.Interfaces;
using Xunit;

namespace DotOS.Tests.Host;

/// <summary>
/// An app's manifest (#58, #59) in the drivers' <c>key = value</c> form: <c>services</c>, its quota and <c>restart</c>;
/// anything else is refused. And the policy that bounds it.
/// </summary>
public sealed class AppManifestTests
{
    [Fact]
    public void RestartOnCrashIsReadAndNeverIsTheDefault()
    {
        Assert.True(AppManifest.TryParse("; an app\nrestart = on-crash   # after a crash only\n", out var manifest, out var error), error);
        Assert.Equal(AppRestart.OnCrash, manifest.Restart);
        Assert.True(AppManifest.TryParse("restart = never", out manifest, out error), error);
        Assert.Equal(AppRestart.Never, manifest.Restart);
        Assert.True(AppManifest.TryParse("", out manifest, out error), error);
        Assert.Equal(AppRestart.Never, manifest.Restart);
        Assert.Equal(AppRestart.Never, AppManifest.Default.Restart);
    }

    [Theory]
    [InlineData("restart = always", "a bad restart value")]
    [InlineData("restart = on-crash\nrestart = never", "appears twice")]
    [InlineData("devices = all", "an unknown key")]
    [InlineData("services = time, device", "an unknown service 'device'")]
    [InlineData("services = input", "an unknown service 'input'")]
    [InlineData("services = time, time", "the service 'time' appears twice")]
    [InlineData("memory_mib = 0", "a bad memory_mib value")]
    [InlineData("services = network", "an unknown service 'network'")]
    [InlineData("services = windows", "an unknown service 'windows'")]
    [InlineData("network = lan", "an unknown network 'lan'")]
    [InlineData("network =", "an unknown network ''")]
    [InlineData("network = local, local", "the network 'local' appears twice")]
    [InlineData("listen = tcp/80", "'listen' needs 'network'")]
    [InlineData("network = local\nlisten = 80", "a bad port '80'")]
    [InlineData("network = local\nlisten = tcp/0", "a bad port 'tcp/0'")]
    [InlineData("network = local\nlisten = tcp/65536", "a bad port 'tcp/65536'")]
    [InlineData("network = local\nlisten = udp/53, tcp/80, udp/53", "the port 'udp/53' appears twice")]
    [InlineData("network = local\nlisten = tcp/1,tcp/2,tcp/3,tcp/4,tcp/5,tcp/6,tcp/7,tcp/8,tcp/9", "more than 8 ports")]
    [InlineData("data = read", "an unknown use of data 'read'")]
    [InlineData("data = write, write", "the use of data 'write' appears twice")]
    [InlineData("data =", "an unknown use of data ''")]
    [InlineData("threads = -1", "a bad threads value")]
    [InlineData("capabilities = 12x", "a bad capabilities value")]
    [InlineData("restart", "is not 'key = value'")]
    public void AnythingElseIsRefused(string text, string expected)
    {
        Assert.False(AppManifest.TryParse(text, out _, out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void TheNetworkIsNothingUnlessItIsNamed()
    {
        Assert.Equal((AppAccess.None, 0, ""), (AppManifest.Default.Network, AppManifest.Default.Ports.Length, AppManifest.Default.NetworkText));
        Assert.True(AppManifest.TryParse("listen = udp/5353, tcp/8080,tcp/443\nnetwork = internet, machine\n", out var manifest, out var error), error);
        Assert.Equal(AppAccess.Internet | AppAccess.Machine, manifest.Network);
        Assert.Equal(new byte[] { 6, 1, 187, 6, 31, 144, 17, 20, 233 }, manifest.Ports);
        Assert.Equal("machine, internet; TCP 443, TCP 8080 and UDP 5353", manifest.NetworkText);
        Assert.True(ListenPorts.Has(manifest.Ports, ListenPorts.Tcp, 443));
        Assert.False(ListenPorts.Has(manifest.Ports, ListenPorts.Udp, 443) || ListenPorts.Has(manifest.Ports, ListenPorts.Tcp, 444));
    }

    [Theory]
    [InlineData("", AppPermissions.None)]
    [InlineData("services = time, console, gui", AppPermissions.Time | AppPermissions.Console | AppPermissions.Gui)]
    [InlineData("network = machine\nlisten = tcp/80", AppPermissions.NetworkMachine | AppPermissions.Listen)]
    [InlineData("network = local, internet\nlisten = tcp/80", AppPermissions.NetworkLocal | AppPermissions.NetworkInternet | AppPermissions.Listen)]
    [InlineData("network = internet", AppPermissions.NetworkInternet)]
    [InlineData("data = write", AppPermissions.DataWrite)]
    [InlineData("data = shared-write, shared-read", AppPermissions.SharedRead | AppPermissions.SharedWrite)]
    public void TheManifestSaysWhatTheOwnerCanRefuse(string text, AppPermissions expected) => Assert.Equal(expected, Parse(text).Permissions);

    private static AppManifest Parse(string text)
    {
        Assert.True(AppManifest.TryParse(text, out var manifest, out var error), error);
        return manifest;
    }

    [Fact]
    public void SettingsPassThroughForConfigWithTheWholeText()
    {
        const string text = "services = time\nconfig.greeting = string hello\n";
        Assert.True(AppManifest.TryParse(text, out var manifest, out var error), error);
        Assert.Equal(text, manifest.Text);
        Assert.False(AppManifest.TryParse("config. = int 1", out _, out _));
    }

    [Fact]
    public void ServicesAndQuotaAreReadAndDefaultToNoneAndTheUsualQuota()
    {
        Assert.True(AppManifest.TryParse("services = gui, time\nmemory_mib = 32\nthreads = 8\ncapabilities = 128\n", out var manifest, out var error), error);
        Assert.Equal(AppServices.Gui | AppServices.Time, manifest.Services);
        Assert.Equal((32UL, 8UL, 128UL), (manifest.MemoryMiB, manifest.Threads, manifest.Capabilities));
        Assert.Equal(AppServices.None, AppManifest.Default.Services);
        Assert.Equal((16UL, 16UL, 64UL), (AppManifest.Default.MemoryMiB, AppManifest.Default.Threads, AppManifest.Default.Capabilities));
    }

    [Theory]
    [InlineData("memory_mib = 64", null)]
    [InlineData("memory_mib = 65", "65 MiB")]
    [InlineData("threads = 33", "33 threads")]
    [InlineData("capabilities = 257", "257 capabilities")]
    public void ThePolicyBoundsTheQuota(string text, string? refusal)
    {
        Assert.True(AppManifest.TryParse(text, out var manifest, out var error), error);
        var reason = AppPolicy.Refusal(manifest);
        if (refusal == null)
            Assert.Null(reason);
        else
            Assert.Contains(refusal, reason);
    }
}
