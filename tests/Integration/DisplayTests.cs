using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The Display subsystem as a person at the screen, the keyboard and the mouse uses it. The console (#94): what the shell writes is there, what they type gets to it, the
/// pointer moves, a trusted prompt is shown and answered, and all of it again after the framebuffer's driver, Console, Display and Input ended one after the other. Windows
/// (#95): one above another, keys for one at a time, the prompt above them, and what happens when an app or Display ends.
/// </summary>
public sealed partial class DisplayTests
{
    private const string Prompt = "[ dotOS trusted prompt ]";
    private const string Utc = "(dk> )?20[0-9][0-9]-[01][0-9]-[0-3][0-9] [0-2][0-9]:[0-5][0-9]:[0-5][0-9] UTC.*";
    private const string App = "user window-app: ";
    private static readonly (int, int, int) s_red = (0xE0, 0, 0);
    private static readonly (int, int, int) s_blue = (0, 0, 0xE0);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonAtTheMachineSeesAndUsesTheConsole(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch);
        var shell = person.Shell;
        await shell.SeeAsync("user display: holds endpoint\\(receive\\)( endpoint\\(send\\)){4}");
        await person.SeeTextAsync(lines => lines.Any(line => line.StartsWith("dotOS shell;", StringComparison.Ordinal)), "the shell's first line");
        await TypeAndSeeAsync();

        // Nothing is drawn of a pointer before there is one, and where it was the picture is whole again.
        Assert.Null(ScreenText.Pointer(await person.LookAsync()));
        var first = await person.MoveAsync(30, 20, null);
        var second = await person.MoveAsync(-10, 15, first);
        Assert.True(second.X < first.X && second.Y > first.Y, $"{arch}: from {first} the pointer went to {second}");
        await person.MoveToCornerAsync();
        await person.MoveAsync(100, 100, (0, 0));

        await RefuseAtThePromptAsync(person);
        await TypeAndSeeAsync();

        await shell.AskAsync("drv kill boot-framebuffer", "user device: boot-framebuffer ended unexpectedly; restarting it");
        await shell.SeeAsync(PersonAtScreen.Showing, 2);
        await TypeAndSeeAsync();

        // Init kills Console once the shell has ended twice, then with each further time Display and Input.
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.AskAsync("exit", "user init: restarted console");
        await shell.SeeAsync("user console: serving", 2);
        await TypeAndSeeAsync();

        var shown = person.Qemu.CountLines(PersonAtScreen.Showing);
        await shell.AskAsync("exit", "user init: restarted display");
        await shell.SeeAsync(PersonAtScreen.Showing, shown + 1);
        // The new one has the text from before.
        await person.SeeTextAsync(lines => lines.Any(line => ShownUtc().IsMatch(line)), "the text from before Display ended");
        await TypeAndSeeAsync();

        await shell.AskAsync("exit", "user init: restarted input");
        await TypeAndSeeAsync();
        await person.MoveAsync(20, 20, null);

        Assert.Equal(0, person.Qemu.CountLines("user device-tests: an event went past Display"));
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);

        // On the keyboard, and the answer on the screen. Again when nothing came: an Input that has just started has no subscriber for a moment.
        async Task TypeAndSeeAsync()
        {
            var before = Times(await person.LookAsync());
            for (var attempt = 0; attempt < 4; attempt++)
            {
                await person.TypeLineAsync("time");
                if (await person.IsSeenAsync(screen => Times(screen) is var times && (times.Count > before.Count || !times.SequenceEqual(before)), TimeSpan.FromSeconds(10)))
                    return;
            }

            Assert.Fail(await person.DescribeAsync("the answer to what was typed"));
        }
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonAtTheMachineUsesWindows(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch);
        var shell = person.Shell;

        // Started from the keyboard, a window gets it, and the shell does not.
        await person.TypeLineAsync("run window-app red");
        await shell.SeeAsync(App + "red has the keys");
        await shell.SeeAsync(App + "red is on the screen");
        await person.SeeAsync(screen => Count(screen, s_red) == 200 * 120 && Is(screen, 32, 32, s_red) && Is(screen, 231, 151, s_red), "the red window at its place");
        await person.TypeAsync('a');
        await shell.SeeAsync(App + "red key a");

        // The next one was asked for after that, and lies above the first.
        await shell.AskAsync("run window-app blue", App + "blue is open");
        await shell.SeeAsync(App + "red lost the keys");
        await person.SeeAsync(screen => Count(screen, s_blue) == 200 * 120 && Is(screen, 64, 64, s_blue) && Is(screen, 58, 64, s_red), "the blue window above the red one");
        await person.TypeAsync('b');
        await shell.SeeAsync(App + "blue key b");

        // A click brings the first back, larger when it is asked to be.
        await person.ClickAtAsync(45, 50);
        await shell.SeeAsync(App + "red pressed at (9|1[0-7]) (1[4-9]|2[0-2])");
        await shell.SeeAsync(App + "blue lost the keys");
        await person.SeeAsync(screen => Is(screen, 100, 100, s_red), "the red window above the blue one");
        await person.TypeAsync('r');
        await person.SeeAsync(screen => Is(screen, 331, 251, s_red) && Count(screen, s_blue) == 0, "the red window larger");
        await person.TypeAsync('m');
        await person.SeeAsync(screen => Is(screen, 420, 300, s_red) && Is(screen, 719, 519, s_red) && Count(screen, s_blue) > 100 * 120, "the red window elsewhere");

        // The console gets the keys by a click on it, and no window does.
        await person.ClickAtAsync(400, 60);
        await shell.SeeAsync(App + "red lost the keys", 2);
        var times = person.Qemu.CountLines(Utc);
        await person.TypeLineAsync("time");
        await shell.SeeAsync(Utc, times + 1);
        Assert.Equal(0, person.Qemu.CountLines(App + "(red|blue) key t"));

        // The prompt is above both, and its answer no window's; then they are back.
        // Below the lines that the prompt will be on.
        await person.ClickAtAsync(80, 170);
        await shell.SeeAsync(App + "blue has the keys", 2);
        await RefuseAtThePromptAsync(person, () => person.SeeAsync(screen => Count(screen, s_red) + Count(screen, s_blue) == 0, "nothing over the prompt"));
        await person.SeeAsync(screen => Count(screen, s_red) != 0 && Count(screen, s_blue) > 100 * 120, "the windows after the prompt");
        await shell.SeeAsync(App + "blue has the keys", 3);
        Assert.Equal(0, person.Qemu.CountLines(App + "(red|blue) key n"));
        Assert.Equal(1, person.Qemu.CountLines(App + "blue key b"));

        // An app that ends takes its window along; the other stays and does not get the keys unasked.
        await person.TypeAsync('q');
        await person.SeeAsync(screen => Count(screen, s_blue) == 0 && Count(screen, s_red) != 0, "the red window alone");
        await person.TypeLineAsync("time");
        await shell.SeeAsync(Utc, times + 2);

        // Display ends, and the window is back by itself.
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.AskAsync("exit", "user init: restarted console");
        await shell.SeeAsync("user console: serving", 2);
        await shell.AskAsync("exit", "user init: restarted display");
        await shell.SeeAsync(App + "red has the keys", 3);
        await person.SeeAsync(screen => Count(screen, s_red) > 250 * 220, "the red window of the new Display");
        await person.TypeAsync('c');
        await shell.SeeAsync(App + "red key c");

        // Nothing happens, and it sleeps: what is counted is the key itself, down and up.
        await person.TypeAsync('w');
        await shell.SeeAsync(App + "red woke [0-9]+ times");
        await Task.Delay(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await person.TypeAsync('w');
        await shell.SeeAsync(App + "red woke [0-9]+ times", 2);
        Assert.Equal(2, person.Qemu.CountLines(App + "red woke [0-9]+ times"));
        await shell.SeeAsync(App + "red woke [0-3] times");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
    }

    // The owner answers at the machine, and nobody else sees the answer.
    private static async Task RefuseAtThePromptAsync(PersonAtScreen person, Func<Task>? meanwhile = null)
    {
        var asked = DeployTests.DeployAsync(person.Port, "package-app-1.0.0.dkpkg");
        await person.SeeAsync(screen => ScreenText.Lines(screen, isInverse: true).Any(line => line.Trim() == Prompt), "the trusted prompt");
        if (meanwhile != null)
            await meanwhile();
        // For its first second it takes no answer.
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);
        await person.TypeLineAsync("n");
        Assert.Equal((false, "not installed: the owner did not allow it"), await asked);
    }

    private static bool Is(Screen screen, int x, int y, (int, int, int) colour) => screen.At(x, y) is var (red, green, blue) && (red, green, blue) == colour;

    // The pointer covers some of them.
    private static int Count(Screen screen, (int, int, int) colour)
    {
        var count = 0;
        for (var y = 0; y < screen.Height; y++)
        {
            for (var x = 0; x < screen.Width; x++)
                count += Is(screen, x, y, colour) ? 1 : 0;
        }

        return count;
    }

    private static List<string> Times(Screen screen) => [.. ScreenText.Lines(screen).Where(line => ShownUtc().IsMatch(line))];

    [GeneratedRegex("^20[0-9][0-9]-[01][0-9]-[0-3][0-9] [0-2][0-9]:[0-5][0-9]:[0-5][0-9] UTC")]
    private static partial Regex ShownUtc();
}
