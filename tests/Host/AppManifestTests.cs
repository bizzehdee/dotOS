using DotKernel.ApiNative;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>An app's manifest (#58): <c>restart</c> only, in the drivers' <c>key = value</c> form; anything else is refused.</summary>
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
    [InlineData("capabilities = all", "an unknown key")]
    [InlineData("restart", "is not 'key = value'")]
    public void AnythingElseIsRefused(string text, string expected)
    {
        Assert.False(AppManifest.TryParse(text, out _, out var error));
        Assert.Contains(expected, error);
    }
}
