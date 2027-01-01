using Xunit;

namespace DotOS.Tests.Integration.Infrastructure;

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

    /// <summary>Until the machine's own keyboard counts: with a screen, no key does before Display knows whether there is a lock.</summary>
    public async Task SeeThatKeysCountAsync()
    {
        await SeeAsync("page tables: .*");
        if (qemu.CountLines("page tables: .* framebuffer 0 bytes.*") == 0)
            await SeeAsync("user display: knows whether there is a lock");
    }

    /// <summary>
    /// Answers the owner's question at the text prompt. Its line is there once it is answered, and in its first second it takes no answer: this one is given until one counts.
    /// </summary>
    public async Task AnswerAsync(string question, string answer)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await AskAsync(answer, $".*{question}\\? \\(y/n, or o for only this time\\) {(answer == "y" ? "yes" : "no")}");
    }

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
