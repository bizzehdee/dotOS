using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace DotOS.Tests.Integration.Infrastructure;

/// <summary>What a finished (or timed-out) external process produced.</summary>
public sealed record ProcessResult(int? ExitCode, string StandardOutput, string StandardError, bool TimedOut)
{
    /// <summary>Both streams, for assertion messages.</summary>
    public string Transcript => $"exit code: {(TimedOut ? "timed out" : ExitCode?.ToString())}\n--- stdout ---\n{StandardOutput}\n--- stderr ---\n{StandardError}";
}

/// <summary>A started external process whose output is collected, and which is killed with its children on disposal.</summary>
public sealed class ExternalProcess : IAsyncDisposable
{
    private readonly Process _process;
    private readonly StringBuilder _standardOutput = new();
    private readonly StringBuilder _standardError = new();
    private readonly Lock _outputLock = new();
    private readonly List<(Regex Pattern, TaskCompletionSource Seen)> _lineWaiters = [];

    private ExternalProcess(Process process) => _process = process;

    /// <summary>
    /// Starts <paramref name="fileName"/> with <paramref name="arguments"/>. Standard input is closed
    /// unless <paramref name="keepStandardInputOpen"/>, for <see cref="WriteInputAsync"/>. <paramref name="environment"/>
    /// adds to, or replaces, this process's environment variables.
    /// </summary>
    public static ExternalProcess Start(
        string fileName, IEnumerable<string> arguments, string workingDirectory, bool keepStandardInputOpen = false,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            startInfo.Environment[name] = value;
        var process = new Process { StartInfo = startInfo };
        var external = new ExternalProcess(process);
        process.OutputDataReceived += (_, e) => external.Append(external._standardOutput, e.Data);
        process.ErrorDataReceived += (_, e) => external.Append(external._standardError, e.Data);
        process.Start();
        if (!keepStandardInputOpen)
            process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return external;
    }

    /// <summary>Runs a process to completion, or kills it after <paramref name="timeout"/>.</summary>
    public static async Task<ProcessResult> RunAsync(
        string fileName, IEnumerable<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        await using var process = Start(fileName, arguments, workingDirectory, environment: environment);
        return await process.WaitAsync(timeout, cancellationToken);
    }

    /// <summary>Waits for the process to exit, killing it and its children after <paramref name="timeout"/>.</summary>
    public async Task<ProcessResult> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var timedOut = false;
        try
        {
            await _process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            Kill();
            await _process.WaitForExitAsync(CancellationToken.None);
        }

        // The parameterless wait returns only once the redirected streams have been read to the end.
        await _process.WaitForExitAsync(CancellationToken.None);
        lock (_outputLock)
        {
            return new ProcessResult(timedOut ? null : _process.ExitCode, _standardOutput.ToString(), _standardError.ToString(), timedOut);
        }
    }

    /// <summary>
    /// Waits until a line of standard output matches <paramref name="pattern"/> as a whole, or the
    /// process exits, or <paramref name="timeout"/> passes. True only for a matching line.
    /// </summary>
    public async Task<bool> WaitForLineAsync(string pattern, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var regex = new Regex($"^{pattern}$");
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_outputLock)
        {
            foreach (var line in _standardOutput.ToString().Split('\n'))
            {
                if (regex.IsMatch(line.TrimEnd('\r')))
                    return true;
            }

            _lineWaiters.Add((regex, seen));
        }

        var exited = _process.WaitForExitAsync(cancellationToken);
        var finished = await Task.WhenAny(seen.Task, exited, Task.Delay(timeout, cancellationToken));
        return finished == seen.Task;
    }

    public int ProcessId => _process.Id;

    public bool HasExited => _process.HasExited;

    /// <summary>Standard output so far.</summary>
    public string OutputSoFar
    {
        get
        {
            lock (_outputLock)
                return _standardOutput.ToString();
        }
    }

    /// <summary>How many lines of standard output match <paramref name="pattern"/> as a whole.</summary>
    public int CountLines(string pattern)
    {
        var regex = new Regex($"^{pattern}$");
        return OutputSoFar.Split('\n').Count(line => regex.IsMatch(line.TrimEnd('\r')));
    }

    /// <summary>Waits until <paramref name="count"/> lines match, the process exits, or <paramref name="timeout"/> passes.</summary>
    public async Task<bool> WaitForLinesAsync(string pattern, int count, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.StartNew();
        while (CountLines(pattern) < count)
        {
            if (_process.HasExited || deadline.Elapsed > timeout)
                return CountLines(pattern) >= count;
            await Task.Delay(100, cancellationToken);
        }

        return true;
    }

    /// <summary>Writes <paramref name="text"/> to the process's standard input, which must have been kept open.</summary>
    public async Task WriteInputAsync(string text)
    {
        await _process.StandardInput.WriteAsync(text);
        await _process.StandardInput.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Kill();
        await _process.WaitForExitAsync(CancellationToken.None);
        _process.Dispose();
    }

    private void Kill()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // It exited between the check and the kill.
        }
    }

    private void Append(StringBuilder target, string? line)
    {
        if (line is null)
            return;
        lock (_outputLock)
        {
            target.AppendLine(line);
            if (target != _standardOutput)
                return;
            for (var i = _lineWaiters.Count - 1; i >= 0; i--)
            {
                if (_lineWaiters[i].Pattern.IsMatch(line.TrimEnd('\r')))
                {
                    _lineWaiters[i].Seen.TrySetResult();
                    _lineWaiters.RemoveAt(i);
                }
            }
        }
    }
}
