using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotOS.Tools.Dk;

/// <summary>A method at a place in a program. Without debug information there is no file.</summary>
public sealed record SourcePlace(string Method, string? File, int Line)
{
    public override string ToString() => File == null ? Method : $"{Method} in {File}:{Line.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// <c>dk symbolize</c> (#206): crash reports, or anything that has some in it, with the methods and lines under each place. Log writes a place as
/// <c>+0x1234 of build 0123456789abcdef</c>, which says nothing about where the program was.
/// </summary>
/// <param name="find">The file of a build, or null.</param>
/// <param name="read">What is at an address of that file, the innermost method first; empty for nothing.</param>
public sealed partial class CrashReports(Func<string, string?> find, Func<string, ulong, IReadOnlyList<SourcePlace>> read)
{
    /// <summary>How many places there were, and for how many of them something was found.</summary>
    public int Places { get; private set; }

    public int Found { get; private set; }

    /// <summary>Line by line, so that it also follows a machine that runs.</summary>
    public async Task TranslateAsync(TextReader input, TextWriter output)
    {
        while (await input.ReadLineAsync() is { } line)
        {
            await output.WriteLineAsync(Plain(line));
            foreach (Match match in Place().Matches(line))
            {
                foreach (var text in Name(match.Groups[2].Value, ulong.Parse(match.Groups[1].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)))
                    await output.WriteLineAsync("    " + text);
            }

            await output.FlushAsync();
        }
    }

    private IEnumerable<string> Name(string build, ulong address)
    {
        Places++;
        if (find(build) is not { } file)
            return [$"(no program of build {build} here: it was built again since, or elsewhere)"];
        var places = read(file, address);
        if (places.Count == 0)
            return [$"({Path.GetFileName(file)} has nothing there)"];
        Found++;
        return places.Select((place, i) => (i == 0 ? "at " : "inlined in ") + Plain(place.ToString()));
    }

    /// <summary>What <c>llvm-symbolizer --output-style=JSON</c> says about one address.</summary>
    public static IReadOnlyList<SourcePlace> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return [.. document.RootElement[0].GetProperty("Symbol").EnumerateArray()
                .Select(symbol => (Method: symbol.GetProperty("FunctionName").GetString(), File: symbol.GetProperty("FileName").GetString(), Line: symbol.GetProperty("Line").GetInt32()))
                .Where(symbol => !string.IsNullOrEmpty(symbol.Method))
                .Select(symbol => new SourcePlace(symbol.Method!, string.IsNullOrEmpty(symbol.File) ? null : symbol.File, symbol.Line))];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or ArgumentOutOfRangeException or FormatException)
        {
            return [];
        }
    }

    // A program's own lines are in its report, and a terminal acts on more than they should do.
    internal static string Plain(string line)
    {
        line = Escape().Replace(line, "");
        if (!line.Any(IsControl))
            return line;
        var text = new StringBuilder(line.Length);
        foreach (var c in line)
            text.Append(IsControl(c) ? '?' : c);
        return text.ToString();

        static bool IsControl(char c) => char.IsControl(c) && c != '\t';
    }

    [GeneratedRegex(@"\+0x([0-9a-f]{1,16}) of build ([0-9a-f]{16})(?![0-9a-f])")]
    private static partial Regex Place();

    // Colours and the like, which a log of the serial line has.
    [GeneratedRegex("\u001b\\[[0-9;?=]*[A-Za-z]")]
    private static partial Regex Escape();
}
