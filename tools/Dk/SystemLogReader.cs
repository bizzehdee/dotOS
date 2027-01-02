using System.Globalization;
using System.Text;

namespace DotOS.Tools.Dk;

/// <summary>An event of the system's log: when, in nanoseconds since the start, from whom, and how much it matters.</summary>
public sealed record SystemEvent(ulong Number, ulong Time, int Level, string Component, string Message)
{
    private const int Fields = 5;
    private static readonly string[] s_levels = ["debug", "info", "warning", "error", "audit", "crash"];

    public static IReadOnlyList<string> Levels => s_levels;

    /// <summary>A line as the Debug subsystem sends it; null for anything else.</summary>
    public static SystemEvent? Parse(string line)
    {
        var parts = line.Split('|', Fields);
        return parts.Length == Fields && Number(parts[0], out var number) && Number(parts[1], out var time) && Number(parts[2], out var level) && level < (ulong)s_levels.Length && parts[3].Length != 0
            ? new SystemEvent(number, time, (int)level, parts[3], Unescaped(parts[4])) : null;

        static bool Number(string text, out ulong value) => ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>For a person, without anything that a terminal would act on.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"[{Time / 1_000_000_000,5}.{Time / 1000 % 1_000_000:d6}] {s_levels[Level],-7} {CrashReports.Plain(Component)}: ")
        + string.Join("\n    ", Message.Split('\n').Select(CrashReports.Plain));

    private static string Unescaped(string text)
    {
        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length)
                plain.Append(text[i]);
            else
                plain.Append(text[++i] switch { 'n' => '\n', 'r' => '\r', var other => other });
        }

        return plain.ToString();
    }
}

/// <summary>Which events <c>dk logs</c> shows.</summary>
public sealed record LogFilter(string? Component, int Level)
{
    /// <summary>The component by its whole name, or by its beginning up to a dot.</summary>
    public bool Shows(SystemEvent each) => each.Level >= Level
        && (Component == null || each.Component == Component || each.Component.StartsWith(Component + ".", StringComparison.Ordinal));
}

/// <summary><c>dk logs</c> (#207): the log of a running machine, over its debug line.</summary>
public static class SystemLogReader
{
    private const string NotAllowed = "E02";
    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(200);

    /// <param name="show">Gets each event that <paramref name="filter"/> lets through.</param>
    /// <returns>What is wrong, for a person to read; empty when all was read, or <paramref name="cancellation"/> ended following.</returns>
    public static async Task<string> ReadAsync(DebugLine line, LogFilter filter, bool follow, Action<SystemEvent> show, Action<string> say, CancellationToken cancellation)
    {
        if (await line.AskAsync("qSupported:swbreak+", cancellation) == null)
            return "the machine does not answer: was it started with --debug-port, is it up, and is nothing else on the line?";
        var problem = await AppDebugging.EnableAsync(line, say, cancellation);
        if (problem.Length != 0)
            return problem;
        var (at, expected) = ("0,0", 0UL);
        var rest = new StringBuilder();
        try
        {
            while (true)
            {
                var answer = await line.AskAsync("qDotOS.Log:" + at, cancellation);
                if (answer is null or "" or NotAllowed)
                    return answer == null ? "the machine stopped answering" : answer.Length == 0 ? "the system of this machine is older, and gives no logs" : "the machine does not let its logs be read";
                var parts = answer.Split(';');
                if (parts.Length != 2 || !parts[0].Contains(',', StringComparison.Ordinal) || !DebugLine.TryBytes(parts[1], out var bytes))
                    return "the machine gave something that is no log";
                if (bytes.Length == 0)
                {
                    if (!follow)
                        return "";
                    await Task.Delay(BetweenLooks, cancellation);
                    continue;
                }

                at = parts[0];
                rest.Append(Encoding.Latin1.GetString(bytes));
                var lines = rest.ToString().Split('\n');
                rest.Clear().Append(lines[^1]);
                foreach (var text in lines[..^1])
                {
                    if (SystemEvent.Parse(text) is not { } each)
                        return "the machine gave something that is no log";
                    // One that was dropped while it was read may come up to a point, and is then followed by a later one.
                    if (each.Number > expected)
                        say($"{each.Number - expected} events {(expected == 0 ? "from before are only in /System/Logs of the machine" : "were dropped before they could be read")}");
                    expected = each.Number + 1;
                    if (filter.Shows(each))
                        show(each);
                }
            }
        }
        catch (OperationCanceledException) when (follow)
        {
            return "";
        }
    }
}
