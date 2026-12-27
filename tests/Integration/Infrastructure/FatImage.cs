using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Xunit;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>A disk's image with one FAT32 volume in a GPT, which dosfstools and mtools make and read (#76, #72).</summary>
public static class FatImage
{
    public const int Sector = 512;
    public const int FirstSector = 2048;
    private const int DiskBytes = 24 * 1024 * 1024;
    private const int VolumeSectors = 40960;

    public static async Task MakeAsync(string image, string label, int sectorsPerCluster, CancellationToken cancellation)
    {
        var directory = Path.GetDirectoryName(image)!;
        await using (var file = File.Create(image))
            file.SetLength(DiskBytes);
        await RunAsync(directory, cancellation, "bash", "-c", $"printf 'label: gpt\\nstart={FirstSector}, size={VolumeSectors}, type=uefi\\n' | sfdisk --quiet \"$1\"", "sfdisk", image);
        await RunAsync(directory, cancellation, "mkfs.fat", "-F", "32", "-n", label, "-s", $"{sectorsPerCluster}", "--offset", $"{FirstSector}", image, $"{VolumeSectors / 2}");
    }

    /// <summary>The disk's sector that the root directory begins at.</summary>
    public static async Task<int> RootSectorAsync(string image, CancellationToken cancellation)
    {
        await using var disk = File.OpenRead(image);
        disk.Position = FirstSector * Sector;
        var start = new byte[Sector];
        await disk.ReadExactlyAsync(start, cancellation);
        // Of the boot sector: sectors per cluster, reserved sectors, tables, sectors per table, and the root directory's cluster.
        var tables = start[16] * BinaryPrimitives.ReadInt32LittleEndian(start.AsSpan(36));
        return FirstSector + BinaryPrimitives.ReadUInt16LittleEndian(start.AsSpan(14)) + tables + (BinaryPrimitives.ReadInt32LittleEndian(start.AsSpan(44)) - 2) * start[13];
    }

    /// <summary>Copies every file out of the volume, and returns the directory that they are in then.</summary>
    /// <param name="image">The disk.</param>
    /// <param name="isClean">fsck.fat has to find nothing wrong first, and the volume has to say that it was finished with.</param>
    /// <param name="what">For the message when something is wrong.</param>
    /// <param name="cancellation">Ends it.</param>
    public static async Task<string> ReadAsync(string image, bool isClean, string what, CancellationToken cancellation)
    {
        var directory = Path.GetDirectoryName(image)!;
        var volume = image + ".fat";
        await using (var disk = File.OpenRead(image))
        await using (var copy = File.Create(volume))
        {
            disk.Position = FirstSector * Sector;
            await disk.CopyToAsync(copy, cancellation);
            copy.SetLength(VolumeSectors * Sector);
        }

        if (isClean)
        {
            var check = await ExternalProcess.RunAsync("fsck.fat", ["-n", volume], directory, TimeSpan.FromSeconds(60), cancellation);
            Assert.True(check.ExitCode == 0 && !Regex.IsMatch(check.StandardOutput, "Dirty|wrong|unused"), $"{check.Transcript}\n{what}");
        }

        var into = image + ".files";
        if (Directory.Exists(into))
            Directory.Delete(into, recursive: true);
        Directory.CreateDirectory(into);
        await RunAsync(directory, cancellation, "mcopy", "-s", "-n", "-i", volume, "::/", into);
        return into;
    }

    /// <summary>What file-tests writes: its Pattern with 1.</summary>
    public static byte[] Pattern(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7 + i / 251 + 1))];

    public static async Task RunAsync(string directory, CancellationToken cancellation, string program, params string[] arguments)
    {
        var result = await ExternalProcess.RunAsync(program, arguments, directory, TimeSpan.FromSeconds(60), cancellation);
        Assert.True(result.ExitCode == 0, $"{program} {string.Join(' ', arguments)}: {result.Transcript}");
    }
}
