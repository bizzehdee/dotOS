using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>Settings (#99) as a person uses it by keyboard: another keymap counts at once in every window, and the program holds what it needs and nothing else.</summary>
public sealed class SettingsTests
{
    private const string App = "user gui-app: ";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonChoosesAnotherKeymap(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await shell.SeeAsync("user input: keymap us");

        // The second program in the launcher, and there the second button.
        var height = (await person.LookAsync()).Height;
        await person.PressAsync("meta_l");
        await person.SeeAsync(screen => screen.At(2, height - 38) == (0x20, 0x24, 0x2B), "the launcher");
        await person.PressAsync("tab");
        await person.PressAsync("tab");
        await person.PressAsync("ret");
        await shell.SeeAsync("user settings: holds endpoint\\(send\\) - - - endpoint\\(send\\) endpoint\\(send\\) endpoint\\(send\\)");
        await shell.SeeAsync("user settings: is open");
        await person.PressAsync("tab");
        await person.PressAsync("tab");
        await person.PressAsync("ret");
        await shell.SeeAsync("user input: keymap uk");
        await person.PressAsync("alt", "f4");

        // Shift and 2 are @ on a US keyboard.
        await shell.AskAsync("run gui-app", App + "is open");
        // What is typed before it is there goes nowhere: its list is white.
        await person.SeeAsync(screen => screen.At(100, 200) == (0xFF, 0xFF, 0xFF), "the notes");
        await person.PressAsync("shift", "2");
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "added \"");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
        Assert.DoesNotContain("settings ended", person.Qemu.OutputSoFar);
    }
}
