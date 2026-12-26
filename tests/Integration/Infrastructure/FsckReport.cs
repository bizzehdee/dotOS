using System.Text.RegularExpressions;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>What fsck.fat -n says about a volume.</summary>
internal static class FsckReport
{
    /// <summary>
    /// Whether it says only what it may after a loss of power or a killed driver (#76), a group of lines each: the volume is marked, clusters that nobody has, a
    /// chain that goes on behind its file's end, a second FAT that is behind the first, and one file under both its names, in both directories.
    /// </summary>
    public static bool IsHarmless(string said) => Regex.IsMatch(said, Harmless.Replace("\n", string.Empty));

    private const string Harmless = """
        \A(?:Dirty bit is set\..*\n Automatically removing dirty bit\.\n
        |Reclaimed \d+ unused clusters? \(\d+ bytes\)\.\n
        |Free cluster summary wrong .*\n  Auto-correcting\.\n
        |FATs differ but appear to be intact\.\n  Using first FAT\.\n
        |/.*\n  File size is (?<size>\d+) bytes, cluster chain length is > \d+ bytes\.\n  Truncating file to \k<size> bytes\.\n
        |/(?:sub/)?(?<name>.*?)\ +and\n/(?:sub/)?\k<name>\n  share clusters\.\n  Truncating second to 0 bytes\.\n(?:/(?:sub/)?\k<name>\n  File size is \d+ bytes, cluster chain length is 0 bytes\.\n  Truncating file to 0 bytes\.\n)?
        |Leaving filesystem unchanged\.\n)*\z
        """;

    /// <summary>Its lines without its greeting and its summary, which has the volume's path; empty when all is well.</summary>
    public static string[] Lines(string output, string path) =>
        [.. output.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length != 0 && !line.StartsWith("fsck.fat ", StringComparison.Ordinal) && !line.StartsWith(path, StringComparison.Ordinal))];
}
