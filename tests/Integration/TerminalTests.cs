using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Terminal (#99) as a person uses it by keyboard: its shell does what is typed, an app that is started there reads there, and shell and window end together. The shell on the
/// serial line goes on meanwhile, and nothing of what is typed in the window gets there.
/// </summary>
public sealed class TerminalTests
{
    private const string Prompt = "(dk> )?";
    private const int InkOfItsCaret = 180;          // pixels, and some more; its greeting has a hundred on top of that

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonUsesAShellInAWindow(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await OpenAsync(person);
        await shell.SeeAsync("user terminal: holds endpoint\\(send\\) - - - endpoint\\(receive\\) notification\\(wait\\)");
        await person.TypeLineAsync("mkdir /Home/typed");
        await shell.AskAsync("ls /Home", ".*typed/.*");

        await person.TypeLineAsync("run permission-app read");
        await shell.SeeAsync("user permission-app: waits for a line");
        await person.TypeLineAsync("hello");
        await shell.SeeAsync("user permission-app: read a line of 5");

        // The shell ends, and the window with it.
        await person.TypeLineAsync("exit");
        await person.SeeAsync(screen => !IsOpen(screen), "no terminal");

        // The other way round.
        await OpenAsync(person);
        await person.PressAsync("alt", "f4");
        await person.SeeAsync(screen => !IsOpen(screen), "no terminal");
        await shell.AskAsync("memory", ".*left for more programs: .*");
        var listed = person.Qemu.OutputSoFar[person.Qemu.OutputSoFar.LastIndexOf("program              memory", StringComparison.Ordinal)..];
        Assert.Equal((1, 0), (Lines(listed, "shell "), Lines(listed, "terminal ")));
        foreach (var never in (string[])["panic: ", "mkdir", "say something", "terminal ended", "shell ended", "crash of"])
            Assert.DoesNotContain(never, person.Qemu.OutputSoFar);
    }

    // The fourth program in the launcher. What is typed before the shell has greeted goes nowhere.
    private static async Task OpenAsync(PersonAtScreen person)
    {
        await person.OpenLauncherAsync();
        for (var i = 0; i < 4; i++)
            await person.PressAsync("tab");
        await person.PressAsync("ret");
        await person.SeeAsync(IsOpen, "the terminal with its shell");
    }

    private static bool IsOpen(Screen screen)
    {
        if (screen.At(600, 200) != (0x16, 0x19, 0x1E))
            return false;
        var ink = 0;
        for (var y = 30; y < 100; y++)
        {
            for (var x = 30; x < 600; x++)
                ink += screen.At(x, y) == (0xE6, 0xE9, 0xEE) ? 1 : 0;
        }

        return ink > InkOfItsCaret;
    }

    private static int Lines(string text, string start) => text.Split('\n').Count(line => line.StartsWith(start, StringComparison.Ordinal));
}
