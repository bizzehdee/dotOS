using System.Text.RegularExpressions;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>The guest's serial output as lines, without the terminal control sequences the firmware sends.</summary>
public static partial class SerialOutput
{
    public static IReadOnlyList<string> Lines(string output) =>
        ControlSequence().Replace(output, string.Empty).Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

    /// <summary>Whether some line matches <paramref name="pattern"/> from its start to its end.</summary>
    public static bool HasLine(IReadOnlyList<string> lines, string pattern) =>
        lines.Any(line => Regex.IsMatch(line, $"^(?:{pattern})$"));

    [GeneratedRegex(@"\x1b\[[0-9;=?]*[A-Za-z]")]
    private static partial Regex ControlSequence();
}
