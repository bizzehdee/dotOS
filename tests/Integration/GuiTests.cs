using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>An app with widgets (#96) as a person at the machine uses it, by keyboard and by mouse: text, a button, menus, files by the dialog, and another theme.</summary>
public sealed class GuiTests
{
    private const string App = "user gui-app: ";

    // Where the window comes up, and its size.
    private const int Left = 32;
    private const int Top = 32;
    private const int Width = 420;
    private const int Height = 320;
    private static readonly (byte, byte, byte) s_light = (0xF3, 0xF4, 0xF6);
    private static readonly (byte, byte, byte) s_dark = (0x20, 0x24, 0x2B);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonAtTheMachineUsesWidgets(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch);
        var shell = person.Shell;
        await shell.AskAsync("run gui-app poor", App + "without memory it got 8, with it 0");
        await shell.SeeAsync("gui-app ended with status 0");

        await person.TypeLineAsync("run gui-app");
        await shell.SeeAsync(App + "is open");
        await person.SeeAsync(screen => screen.At(Left + 2, Top + Height - 2) == s_light && screen.At(Left + Width - 1, Top + Height - 1) == s_light, "the window");
        var empty = Dark(await person.LookAsync());
        await person.TypeLineAsync("milk");
        await shell.SeeAsync(App + "added milk");
        await person.SeeAsync(screen => Dark(screen) > empty + 20, "the note in the list");
        await person.TypeAsync('t');
        await person.TypeAsync('e');
        await person.TypeAsync('a');
        await person.ClickAtAsync(Left + 382, Top + 45);
        await shell.SeeAsync(App + "added tea");

        // Saved by the shortcut and Enter, and once more: then it asks first.
        await person.PressAsync("ctrl", "s");
        await person.SeeAsync(screen => screen.At(Left + 2, Top + Height - 2) != s_light, "the shade behind the dialog");
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "saved notes.txt");
        await person.PressAsync("ctrl", "s");
        await person.PressAsync("ret");
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.Equal(1, person.Qemu.CountLines(App + "saved notes.txt"));
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "saved notes.txt", 2);

        // Opened by the menu and the mouse, then chosen by key.
        await person.TypeLineAsync("more");
        await person.ClickAtAsync(Left + 18, Top + 12);
        await person.ClickAtAsync(Left + 30, Top + 36);
        await person.SeeAsync(screen => screen.At(Left + 2, Top + Height - 2) != s_light, "the shade behind the dialog");
        await person.PressAsync("down");
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "opened notes.txt with 2");

        await person.PressAsync("ctrl", "d");
        await person.SeeAsync(screen => screen.At(Left + 2, Top + Height - 2) == s_dark, "the dark window");
        await person.PressAsync("ctrl", "q");
        await shell.SeeAsync(App + "closed: 0");
        await person.SeeAsync(screen => screen.At(Left + 2, Top + Height - 2) != s_dark, "no window");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
    }

    // Pixels of text in the list.
    private static int Dark(Screen screen)
    {
        var count = 0;
        for (var y = Top + 70; y < Top + 120; y++)
        {
            for (var x = Left + 14; x < Left + 200; x++)
                count += screen.At(x, y).Red < 0x60 ? 1 : 0;
        }

        return count;
    }
}
