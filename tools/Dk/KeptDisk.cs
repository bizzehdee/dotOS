namespace DotOS.Tools.Dk;

/// <summary>The system disk of <c>dk run --disk</c> (#199), which keeps what the system writes. It is this run's alone until this object is disposed.</summary>
public sealed class KeptDisk : IDisposable
{
    private FileStream? _lock;

    /// <summary>
    /// Makes <paramref name="path"/> from the image that was built, or takes it as it is, and keeps every other run off it. Null, or why it cannot be used.
    /// </summary>
    public string? Open(string path, string built, Action<string> say)
    {
        try
        {
            if (!File.Exists(path))
            {
                if (!File.Exists(built))
                    return $"{built} is missing: run dk image first";
                // Under its name only once it is whole. Another run may have been faster, and then it is that one's.
                var partial = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.Copy(built, partial);
                    File.Move(partial, path, overwrite: false);
                    say($"made {path} from {built}");
                }
                finally
                {
                    File.Delete(partial);
                }
            }
            else if (File.GetCreationTimeUtc(path) < File.GetLastWriteTimeUtc(built))
            {
                say($"{path} has the system that it was made with, and {built} is newer: delete it to start with that one");
            }

            // On Windows QEMU opens it in a way that keeps others out, and could not beside this.
            if (!OperatingSystem.IsWindows())
                _lock = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return $"cannot use {path}, which another run may have open: {problem.Message}";
        }
    }

    public void Dispose() => _lock?.Dispose();
}
