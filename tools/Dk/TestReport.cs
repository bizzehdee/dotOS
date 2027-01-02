using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DotOS.Tools.Dk;

/// <summary>How <c>dk test</c> (#208) ended, which is its exit code too.</summary>
public enum TestOutcome
{
    Passed = 0,
    Failed = 1,
    NothingTested = 2,
    Crashed = 3,
    SystemStopped = 4,
    TimedOut = 5,
}

/// <summary>
/// What a machine's serial console says about the tests in it. The kernel writes a program's line in one piece under the program's name, but perhaps behind what the shell has
/// begun to write, so a line is looked for anywhere in the machine's. Not safe for threads.
/// </summary>
public sealed partial class TestReport
{
    private const string Questions = "(y/n";
    private readonly StringBuilder _all = new();
    private readonly StringBuilder _line = new();
    private readonly List<string> _lines = [];

    /// <summary>All that came.</summary>
    public string Output => _all.ToString();

    /// <summary>How often the owner was asked something. A question waits at the end of its line.</summary>
    public int Asked { get; private set; }

    /// <summary>How many of them have their answer on the line, unless another line came between.</summary>
    public int Answered { get; private set; }

    public bool HasPanicked { get; private set; }

    public void Add(string text)
    {
        foreach (var c in text)
        {
            _all.Append(c);
            if (c == '\n')
            {
                var line = _line.ToString();
                _line.Clear();
                _lines.Add(line);
                HasPanicked |= Panic().IsMatch(line);
                Answered += AnsweredQuestion().Count(line);
            }
            else if (c != '\r')
            {
                _line.Append(c);
                if (EndsWith(Questions))
                    Asked++;
            }
        }
    }

    public bool Has(string text) => _lines.Any(line => line.Contains(text, StringComparison.Ordinal));

    /// <summary>What program <paramref name="name"/> printed from line <paramref name="from"/> on, which moves to the end.</summary>
    public IEnumerable<string> LinesOf(string name, ref int from)
    {
        var mark = $"user {name}: ";
        var found = new List<string>();
        for (; from < _lines.Count; from++)
        {
            var at = _lines[from].IndexOf(mark, StringComparison.Ordinal);
            if (at >= 0)
                found.Add(_lines[from][(at + mark.Length)..]);
        }

        return found;
    }

    /// <summary>The numbers of a <c>TestRun</c>'s last line; null for any other.</summary>
    public static (int Passed, int Failed)? Result(string line) =>
        LastLine().Match(line) is { Success: true } match && int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var passed)
            && int.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var failed) ? (passed, failed) : null;

    /// <summary>Whether <paramref name="name"/>, an app or a driver, is reported to have crashed.</summary>
    public bool HasCrashed(string name) => Has($"crash of app.{name}: ") || Has($"crash of driver.{name}: ") || Has(name + " was ended by a fault or by the system");

    /// <summary>Whether the shell says that app <paramref name="name"/> has ended by itself.</summary>
    public bool HasEnded(string name) => Has(name + " ended with status ");

    private bool EndsWith(string text)
    {
        if (_line.Length < text.Length)
            return false;
        for (var i = 0; i < text.Length; i++)
        {
            if (_line[_line.Length - text.Length + i] != text[i])
                return false;
        }

        return true;
    }

    // The kernel's own, and not a program's line with that word in it.
    [GeneratedRegex(@"^(?!.*\buser \S+: .*panic: ).*\bpanic: ")]
    private static partial Regex Panic();

    [GeneratedRegex(@"\(y/n[^)]*\) (yes|no)\b")]
    private static partial Regex AnsweredQuestion();

    [GeneratedRegex(@"^tests: ([0-9]+) passed, ([0-9]+) failed$")]
    private static partial Regex LastLine();
}
