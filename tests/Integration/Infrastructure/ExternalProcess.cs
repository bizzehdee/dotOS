using System.Diagnostics;
using System.Text;

namespace DotKernel.Tests.Integration.Infrastructure;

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

    private ExternalProcess(Process process) => _process = process;

    /// <summary>Starts <paramref name="fileName"/> with <paramref name="arguments"/>, standard input closed.</summary>
    public static ExternalProcess Start(string fileName, IEnumerable<string> arguments, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var process = new Process { StartInfo = startInfo };
        var external = new ExternalProcess(process);
        process.OutputDataReceived += (_, e) => external.Append(external._standardOutput, e.Data);
        process.ErrorDataReceived += (_, e) => external.Append(external._standardError, e.Data);
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return external;
    }

    /// <summary>Runs a process to completion, or kills it after <paramref name="timeout"/>.</summary>
    public static async Task<ProcessResult> RunAsync(
        string fileName, IEnumerable<string> arguments, string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await using var process = Start(fileName, arguments, workingDirectory);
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
        }
    }
}
