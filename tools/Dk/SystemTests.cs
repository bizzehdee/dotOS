using System.Diagnostics;
using System.Text;

namespace DotOS.Tools.Dk;

/// <summary>What <c>dk test</c> was asked to do. <paramref name="With"/> is installed first.</summary>
public sealed record DkTests(IReadOnlyList<string> With, TimeSpan Limit);

/// <summary>A package for <see cref="SystemTests"/>.</summary>
public sealed record TestedPackage(string File, bool IsDriver);

/// <summary>A machine with a serial console and a line for packages.</summary>
public interface ITestMachine
{
    /// <summary>What came on the console since the last call; null when the machine has ended. It waits no longer than <paramref name="patience"/>.</summary>
    Task<string?> ReadAsync(TimeSpan patience);

    Task TypeAsync(string text);

    /// <summary>Installs a package. The name it has there, or null and what is wrong.</summary>
    Task<(string? Name, string Problem)> InstallAsync(string package, CancellationToken cancellation);
}

/// <summary>
/// <c>dk test</c> (#208) from the start of the machine on: installs the packages, starts each app among them, and watches what the tests in the last one say. At the console it is the
/// machine's owner, who says yes to each question: no image answers one by itself.
/// </summary>
public sealed class SystemTests(ITestMachine machine, Action<string> say)
{
    private const string Ready = "listening on dotos.deploy";
    private static readonly TimeSpan Look = TimeSpan.FromMilliseconds(200);

    // In its first second a question takes no answer, and a line of the log may hide whether it was taken.
    private static readonly TimeSpan BeforeAnAnswer = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan BeforeAnotherAnswer = TimeSpan.FromSeconds(5);
    private const int MostAnswers = 3;

    // What is typed is echoed. Nobody may have read it, as from a shell that has just started.
    private static readonly TimeSpan BeforeTypingAgain = TimeSpan.FromSeconds(10);

    // For a crash that comes with the end of the program, and for the report of one.
    private static readonly TimeSpan AfterTheEnd = TimeSpan.FromSeconds(2);

    private readonly TestReport _report = new();
    private readonly Stopwatch _sinceStart = Stopwatch.StartNew();
    private TimeSpan _limit;
    private int _asked;
    private int _answers;
    private TimeSpan _answerAt;
    private bool _hasEnded;

    public string Output => _report.Output;

    public async Task<TestOutcome> RunAsync(IReadOnlyList<TestedPackage> packages, TimeSpan limit)
    {
        _limit = limit;
        while (!_report.Has(Ready))
        {
            if (await LookAsync() is { } end)
                return end;
        }

        List<string> installed = [];
        using var stop = new CancellationTokenSource();
        foreach (var package in packages)
        {
            var installing = machine.InstallAsync(package.File, stop.Token);
            while (!installing.IsCompleted)
            {
                if (await LookAsync() is not { } end)
                    continue;
                await stop.CancelAsync();
                await Task.WhenAny(installing);
                return end;
            }

            var (name, problem) = await installing;
            if (name == null)
            {
                say("a package was not installed: " + problem);
                return TestOutcome.NothingTested;
            }

            installed.Add(name);
            if (package != packages[^1] && !package.IsDriver)
                await machine.TypeAsync($"run {name}\r");
        }

        return await WatchAsync(installed, packages[^1].IsDriver);
    }

    private async Task<TestOutcome> WatchAsync(IReadOnlyList<string> installed, bool isDriver)
    {
        var tests = installed[^1];
        var command = "run " + tests;
        var (from, hasSaid, typedAt) = (0, false, TimeSpan.MinValue);
        (int Passed, int Failed)? result = null;
        TimeSpan? endAt = null;
        while (true)
        {
            if (!isDriver && !hasSaid && !_report.Has(command) && (typedAt == TimeSpan.MinValue || _sinceStart.Elapsed - typedAt > BeforeTypingAgain))
            {
                typedAt = _sinceStart.Elapsed;
                await machine.TypeAsync(command + "\r");
            }

            var end = await LookAsync();
            foreach (var line in _report.LinesOf(tests, ref from))
            {
                hasSaid = true;
                if (line.StartsWith("test passed: ", StringComparison.Ordinal) || line.StartsWith("test failed: ", StringComparison.Ordinal))
                    say(CrashReports.Plain(line["test ".Length..]));
                result ??= TestReport.Result(line);
            }

            if (end is TestOutcome.SystemStopped)
                return end.Value;
            var crashed = installed.FirstOrDefault(_report.HasCrashed);
            if (crashed != null || result != null || _report.HasEnded(tests))
                endAt ??= _sinceStart.Elapsed + AfterTheEnd;
            if (endAt == null && end == TestOutcome.TimedOut)
            {
                say(isDriver && !_report.Has($"started {tests} ") ? $"{tests} got no device: is it among --devices?" : $"{tests} did not finish in {_limit.TotalSeconds:0} seconds");
                return end.Value;
            }

            if (endAt == null || _sinceStart.Elapsed < endAt)
                continue;
            if (crashed != null || result == null)
            {
                say(crashed != null ? crashed + " crashed" : tests + " ended before its tests did");
                return TestOutcome.Crashed;
            }

            say($"{result.Value.Passed} passed, {result.Value.Failed} failed");
            return result.Value is { Passed: > 0, Failed: 0 } ? TestOutcome.Passed : TestOutcome.Failed;
        }
    }

    // Reads what there is, and answers a question. Something else than null when it is over.
    private async Task<TestOutcome?> LookAsync()
    {
        if (!_hasEnded)
        {
            var text = await machine.ReadAsync(Look);
            _hasEnded = text == null;
            _report.Add(text ?? "\n");
        }

        if (_report.HasPanicked || _hasEnded)
        {
            // The report of a panic has more lines.
            for (var until = _sinceStart.Elapsed + AfterTheEnd; !_hasEnded && _sinceStart.Elapsed < until;)
            {
                var text = await machine.ReadAsync(Look);
                _hasEnded = text == null;
                _report.Add(text ?? "");
            }

            say(_report.HasPanicked ? "the system stopped" : "the machine ended");
            return TestOutcome.SystemStopped;
        }

        var now = _sinceStart.Elapsed;
        if (_report.Asked != _asked)
            (_asked, _answers, _answerAt) = (_report.Asked, 0, now + BeforeAnAnswer);
        if (_report.Answered < _asked && _answers < MostAnswers && now >= _answerAt)
        {
            (_answers, _answerAt) = (_answers + 1, now + BeforeAnotherAnswer);
            await machine.TypeAsync("y\r");
        }

        return now > _limit ? TestOutcome.TimedOut : null;
    }
}
