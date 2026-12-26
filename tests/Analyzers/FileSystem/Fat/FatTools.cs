using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem.Fat;

/// <summary>dosfstools and mtools, on images in a directory of the test's own under the build's output.</summary>
internal sealed class FatTools : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private int _lastImage;

    // In the build's own directory: a system's temporary one can be in memory.
    public FatTools() => Folder = Directory.CreateDirectory(Path.Combine(Root(), "out", $"test-fat-{Guid.NewGuid():N}")).FullName;

    public string Folder { get; }

    public void Dispose() => Directory.Delete(Folder, recursive: true);

    public async Task<byte[]> FormatAsync(int kibibytes, params string[] options)
    {
        var path = NextImage();
        await using (var file = File.Create(path))
            file.SetLength(kibibytes * 1024L);
        await RunAsync("mkfs.fat", ["-F", "32", "-n", "TESTS", "-i", "12345678", .. options, path]);
        var bytes = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        return bytes;
    }

    /// <summary>What fsck.fat has to say about a volume that it does not change, but for its greeting and its summary; empty when all is well.</summary>
    public async Task<string[]> CheckAsync(byte[] image)
    {
        var path = NextImage();
        await File.WriteAllBytesAsync(path, image);
        var result = await ExternalProcess.RunAsync("fsck.fat", ["-n", path], Folder, Limit, TestContext.Current.CancellationToken);
        File.Delete(path);
        Assert.True(result.ExitCode is 0 or 1, result.Transcript);
        string[] lines = [.. result.StandardOutput.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length != 0 && !line.StartsWith("fsck.fat ", StringComparison.Ordinal) && !line.StartsWith(path, StringComparison.Ordinal))];
        return result.ExitCode == 0 && lines.Length == 0 ? [] : lines.Length == 0 ? [result.Transcript] : lines;
    }

    /// <summary>Puts files from the test's directory on a volume.</summary>
    public async Task<byte[]> PutAsync(byte[] image, string from, string to = "::/")
    {
        var path = NextImage();
        await File.WriteAllBytesAsync(path, image);
        await RunAsync("mcopy", ["-s", "-Q", "-m", "-i", path, from, to]);
        var bytes = await File.ReadAllBytesAsync(path);
        File.Delete(path);
        return bytes;
    }

    /// <summary>Everything on a volume, in a new directory of the test's.</summary>
    public async Task<string> TakeAsync(byte[] image)
    {
        var path = NextImage();
        await File.WriteAllBytesAsync(path, image);
        var into = Directory.CreateDirectory(path + ".files").FullName;
        await RunAsync("mcopy", ["-s", "-Q", "-m", "-n", "-i", path, "::/", into]);
        File.Delete(path);
        return into;
    }

    public async Task RunAsync(string program, string[] arguments)
    {
        var result = await ExternalProcess.RunAsync(program, arguments, Folder, Limit, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.Transcript);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "global.json")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("the repository's root was not found");
    }

    private string NextImage() => Path.Combine(Folder, $"{Interlocked.Increment(ref _lastImage)}.img");
}
