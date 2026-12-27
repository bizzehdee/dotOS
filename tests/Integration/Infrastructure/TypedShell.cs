using Xunit;

namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>
/// A person at the serial line of a system that stays up (#149). Kernel log lines share the port and can split a line, so a command whose answer
/// was not seen is typed again: what it asks for has to stand that.
/// </summary>
internal sealed class TypedShell(ExternalProcess qemu, string arch)
{
    private const int Attempts = 4;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(90);

    public async Task SeeAsync(string pattern, int count = 1) =>
        Assert.True(await qemu.WaitForLinesAsync(pattern, count, StepTimeout, TestContext.Current.CancellationToken),
            $"{arch}: not {count} lines of '{pattern}'.\n{qemu.OutputSoFar}");

    /// <summary>Types a command until a new line matches.</summary>
    public async Task AskAsync(string command, string pattern, int seconds = 15)
    {
        var before = qemu.CountLines(pattern);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            await qemu.WriteInputAsync(command + "\r");
            if (await qemu.WaitForLinesAsync(pattern, before + 1, TimeSpan.FromSeconds(seconds), TestContext.Current.CancellationToken))
                return;
        }

        Assert.Fail($"{arch}: '{command}' never gave '{pattern}'.\n{qemu.OutputSoFar}");
    }
}
