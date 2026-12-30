using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The system's file dialog (#186) as a person uses it by keyboard: an app saves to and reads from /Home, which it cannot reach, and gets only what was picked. Each time
/// the keys go to the dialog and back to the app.
/// </summary>
public sealed class PickerTests
{
    private const string App = "user gui-app: ";
    private const string Asks = "user picker: asks for gui-app";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AnAppGetsTheFileThatThePersonPicks(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user picker: holds endpoint\\(send\\) - - - endpoint\\(receive\\) endpoint\\(send\\)");
        await shell.SeeAsync("user desktop: is there");
        await person.PressAsync("meta_l");
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "is open");
        await person.TypeLineAsync("milk");
        await shell.SeeAsync(App + "added milk");

        // Saved under the name that the app proposes.
        await AskAsync("r", 1);
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "saved notes.txt elsewhere");
        await shell.AskAsync("cat /Home/notes.txt", "milk");
        await person.TypeLineAsync("tea");
        await shell.SeeAsync(App + "added tea");

        // Read: the list has "..", then the file. The app asked only to read, and the session is that file and no directory.
        await AskAsync("e", 2);
        await person.PressAsync("down");
        await person.PressAsync("down");
        await person.PressAsync("ret");
        await shell.SeeAsync(App + "opened notes.txt elsewhere with 1, writing gives 7, others [1-9][0-9]*");

        await AskAsync("e", 3);
        await person.PressAsync("esc");
        await shell.SeeAsync(App + "nothing was picked");
        await person.TypeLineAsync("bread");
        await shell.SeeAsync(App + "added bread");
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);

        // Once it takes keys there is a shade around the dialog, left of its list.
        async Task AskAsync(string key, int times)
        {
            await person.PressAsync("ctrl", key);
            await shell.SeeAsync(Asks, times);
            await person.SeeAsync(IsAsking, "the dialog");
        }
    }

    internal static bool IsAsking(Screen screen)
    {
        for (var left = 64; left < 400; left += 32)
        {
            var (red, green, blue) = screen.At(left + 3, left + 200);
            if (red is > 0x80 and < 0xB0 && Math.Abs(red - green) < 4 && Math.Abs(red - blue) < 6)
                return true;
        }

        return false;
    }
}
