using Xunit;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>The disk image that build.sh makes: where the system volume is on it (build/lib/image.sh), to look at after a boot.</summary>
internal static class SystemDisk
{
    public const int FirstSector = 2048;
    public const int Sectors = 258048;

    /// <summary>On <c>disk.img</c> and <c>disk-console.img</c>, which have room for two systems (#166).</summary>
    public const int PeopleSectors = 520192;

    public const int SectorBytes = 512;

    /// <summary>Copies a partition out of <paramref name="image"/>, for tools that want the volume alone.</summary>
    public static async Task ExtractAsync(string image, int firstSector, long sectors, string volume, CancellationToken cancellation)
    {
        await using var disk = File.OpenRead(image);
        await using var copy = File.Create(volume);
        disk.Position = (long)firstSector * SectorBytes;
        await disk.CopyToAsync(copy, cancellation);
        copy.SetLength(sectors * SectorBytes);
    }

    /// <summary>Runs a tool of the host's, such as mcopy, which has to succeed.</summary>
    public static async Task<string> RunToolAsync(string directory, string program, params string[] arguments)
    {
        var result = await ExternalProcess.RunAsync(program, arguments, directory, TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, $"{program} {string.Join(' ', arguments)}: {result.Transcript}");
        return result.StandardOutput;
    }
}
