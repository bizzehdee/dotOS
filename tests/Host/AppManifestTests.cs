using DotKernel.ApiNative;
using Xunit;

namespace DotKernel.Tests.Host;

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
    [InlineData("services = time, time", "the service 'time' appears twice")]
    [InlineData("memory_mib = 0", "a bad memory_mib value")]
    [InlineData("threads = -1", "a bad threads value")]
    [InlineData("capabilities = 12x", "a bad capabilities value")]
    [InlineData("restart", "is not 'key = value'")]
    public void AnythingElseIsRefused(string text, string expected)
    {
        Assert.False(AppManifest.TryParse(text, out _, out var error));
        Assert.Contains(expected, error);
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
        Assert.True(AppManifest.TryParse("services = input, time\nmemory_mib = 32\nthreads = 8\ncapabilities = 128\n", out var manifest, out var error), error);
        Assert.Equal(AppServices.Input | AppServices.Time, manifest.Services);
        Assert.Equal((32UL, 8UL, 128UL), (manifest.MemoryMiB, manifest.Threads, manifest.Capabilities));
        Assert.Equal(AppServices.None, AppManifest.Default.Services);
        Assert.True(AppManifest.TryParse("services = network\n", out var reaching, out error), error);
        Assert.Equal(AppServices.Network, reaching.Services);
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
