namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>The disk image that build.sh makes: where the system volume is on it (build/lib/image.sh), to look at after a boot.</summary>
internal static class SystemDisk
{
    public const int FirstSector = 2048;
    public const int Sectors = 126976;

    private const int SectorBytes = 512;

    /// <summary>Copies a partition out of <paramref name="image"/>, for tools that want the volume alone.</summary>
    public static async Task ExtractAsync(string image, int firstSector, long sectors, string volume, CancellationToken cancellation)
    {
        await using var disk = File.OpenRead(image);
        await using var copy = File.Create(volume);
        disk.Position = (long)firstSector * SectorBytes;
        await disk.CopyToAsync(copy, cancellation);
        copy.SetLength(sectors * SectorBytes);
    }
}
