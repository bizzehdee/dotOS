using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The desktop (#97) as a person uses it by mouse and keyboard: starting an app, its window's frame, the bar, the trusted prompt above all, what is left when the desktop
/// and then Display end, and shutting down. The shell on the serial line of the same machine says that nothing typed at the desktop reaches it.
/// </summary>
public sealed class DesktopTests
{
    private const string App = "user gui-app: ";
    private const string Prompt = "[ dotOS trusted prompt ]";
    private const int Corner = 32;                          // of the first window's picture, which is as large as the app makes it
    private const int AppWidth = 420;
    private const int AppHeight = 320;
    private const int Title = 28;
    private const int Bar = 36;
    private const int KeyStep = 32;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonAtTheMachineUsesTheDesktop(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: holds endpoint\\(send\\) - endpoint\\(send\\) - endpoint\\(send\\) endpoint\\(send\\) endpoint\\(send\\) notification\\(signal\\)");
        await shell.SeeAsync("user desktop: is there");
        var empty = await person.LookAsync();
        var (width, height) = (empty.Width, empty.Height);
        await person.SeeAsync(IsDesktop, "the background");

        // Typed on the desktop: for nobody. What is typed on the serial line comes later, so the shell has had its time.
        await person.TypeLineAsync("run window-app red");
        await shell.AskAsync("time", ".*20[0-9][0-9]-.* UTC.*");
        Assert.Equal(0, person.Qemu.CountLines(".*window-app.*(open|started).*"));

        // The first of the list, by keyboard alone.
        await OpenFirstAsync();
        await person.SeeAsync(screen => IsWindow(screen, Corner, Corner, AppWidth, AppHeight), "the window at its place");
        await person.TypeLineAsync("milk");
        await shell.SeeAsync(App + "added milk");

        // Moved by its title bar, and made wider at its right edge.
        var by = await person.PullAsync((Corner + 200, Corner - 14), (Corner + 300, Corner + 86));
        var (left, top) = (Corner + by.X, Corner + by.Y);
        await person.SeeAsync(screen => IsWindow(screen, left, top, AppWidth, AppHeight) && screen.At(Corner + 2, Corner + 2) == empty.At(Corner + 2, Corner + 2), "the window elsewhere");
        by = await person.PullAsync((left + AppWidth + 2, top + 150), (left + AppWidth + 82, top + 150));
        var wide = AppWidth + by.X;
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window wider");

        // Maximized it has all but the bar, and then it is back.
        await person.ClickAtAsync(left + wide - 48, top - 14);
        await person.SeeAsync(screen => IsWindow(screen, 0, Title, width, height - Bar - Title), "the window maximized");
        await person.ClickAtAsync(width - 48, 14);
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window as before");

        // The same by keyboard.
        await person.PressAsync("meta_l", "up");
        await person.SeeAsync(screen => IsWindow(screen, 0, Title, width, height - Bar - Title), "the window maximized by keyboard");
        await person.PressAsync("meta_l", "down");
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window as before, by keyboard");
        await person.PressAsync("meta_l", "shift", "left");
        left -= KeyStep;
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window moved by keyboard");
        await person.PressAsync("meta_l", "ctrl", "left");
        wide -= KeyStep;
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window narrower by keyboard");
        await person.PressAsync("meta_l", "down");
        await person.SeeAsync(screen => IsDesktop(screen) && !IsWindow(screen, left, top, wide, AppHeight), "no window after the keyboard");
        await person.PressAsync("alt", "tab");
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window from the keyboard");

        // Minimized by its button and shown by the bar, whose first task is behind its button.
        await person.ClickAtAsync(left + wide - 80, top - 14);
        await person.SeeAsync(screen => IsDesktop(screen) && !IsWindow(screen, left, top, wide, AppHeight), "no window");
        // High enough on the bar for all of the pointer to be on the screen, or it is not found.
        await person.ClickAtAsync(120, height - 26);
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window from the bar");
        await person.TypeLineAsync("tea");
        await shell.SeeAsync(App + "added tea");

        // The prompt covers all of it, and the answer is no text of the app's.
        var asked = DeployTests.DeployAsync(person.Port, "package-app-1.0.0.dkpkg");
        await person.SeeAsync(screen => ScreenText.Lines(screen, isInverse: true).Any(line => line.Trim() == Prompt), "the trusted prompt");
        Assert.False(IsWindow(await person.LookAsync(), left, top, wide, AppHeight));
        // For its first second it takes no answer.
        await person.SeeAsync(CanAnswer, "the prompt's buttons");
        await person.TypeLineAsync("n");
        Assert.Equal((false, "not installed: the owner did not allow it"), await asked);
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight), "the window after the prompt");

        // Without the desktop the window stays. The shell's second end takes the desktop along, and the third Display.
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.AskAsync("exit", "user init: restarted desktop");
        await shell.SeeAsync("user desktop: is there", 2);
        await person.SeeAsync(screen => IsWindow(screen, left, top, wide, AppHeight) && IsDesktop(screen), "the window and the new desktop");
        await person.ClickAtAsync(left + 100, top + 45);
        await person.TypeLineAsync("bread");
        await shell.SeeAsync(App + "added bread");
        await shell.AskAsync("exit", "user init: restarted display");
        await person.SeeAsync(screen => IsDesktop(screen) && IsWindow(screen, Corner, Corner, wide, AppHeight), "the desktop and the window of the new Display");

        // Closed by keyboard. The next one goes with the machine.
        await person.ClickAtAsync(Corner + 100, Corner + 45);
        await person.PressAsync("alt", "f4");
        await shell.SeeAsync(App + "closed: 0");
        // By mouse alone: the button, and then the one below the list, whose first app is chosen already.
        await person.ClickAtAsync(30, height - 26);
        await person.SeeAsync(IsLauncher, "the launcher by mouse");
        var opened = person.Qemu.CountLines(App + "is open");
        await person.ClickAtAsync(40, height - Bar - 25);
        await shell.SeeAsync(App + "is open", opened + 1);
        await person.PressAsync("meta_l");
        await person.SeeAsync(IsLauncher, "the launcher");
        // The last button of its last row.
        await person.ClickAtAsync(220, height - Bar - 20);
        await shell.SeeAsync("user init: stopping everything, then turning the machine off");
        var result = await person.Qemu.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"{arch}: the machine did not stop.\n{result.Transcript}");
        Assert.DoesNotContain("panic: ", result.StandardOutput);

        async Task OpenFirstAsync()
        {
            var open = person.Qemu.CountLines(App + "is open");
            await person.PressAsync("meta_l");
            await person.SeeAsync(IsLauncher, "the launcher");
            await person.PressAsync("ret");
            await shell.SeeAsync(App + "is open", open + 1);
        }

        // Of no window, and with the bar.
        bool IsDesktop(Screen screen) => screen.At(width - 10, height / 2) is var (red, green, blue) && red < green && green < blue && blue is > 0x20 and < 0x60
            && screen.At(width / 2, height - 5) == (0x20, 0x24, 0x2B);

        bool IsLauncher(Screen screen) => screen.At(2, height - Bar - 2) == (0x20, 0x24, 0x2B);
    }

    [Fact]
    public async Task TheMachineCanStartToTheTextConsole()
    {
        _ = RepositoryLayout.KernelImage("x64");
        var cancellation = TestContext.Current.CancellationToken;
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-console-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk-console.img")), disk);
            var socket = Qmp.NewSocketPath();
            await using var qemu = Qemu.StartTestImage("x64", qemuArguments: Qmp.Arguments(socket), image: disk, interactive: true);
            await using var qmp = await Qmp.ConnectAsync(socket, TimeSpan.FromSeconds(60), cancellation);
            await new TypedShell(qemu, "x64").SeeAsync("user init: the system is up");
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (!ScreenText.Lines(await qmp.ScreendumpAsync(cancellation)).Any(line => line.StartsWith("dotOS shell;", StringComparison.Ordinal)))
            {
                Assert.True(DateTime.UtcNow < deadline, $"the shell is not on the screen.\n{qemu.OutputSoFar}");
                await Task.Delay(250, cancellation);
            }

            Assert.Equal(0, qemu.CountLines("user init: started desktop"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>The first button is chosen, which it is once the prompt takes an answer.</summary>
    internal static bool CanAnswer(Screen screen) => ScreenText.Lines(screen, isInverse: true).Any(line => line.Contains("Don't allow", StringComparison.Ordinal));

    // The light paper of its picture is at three corners and not beyond, where the frame is. In the fourth the menu is.
    private static bool IsWindow(Screen screen, int left, int top, int width, int height)
    {
        (int, int, int) paper = (0xF3, 0xF4, 0xF6);
        return screen.At(left + 2, top + height - 2) == paper && screen.At(left + width - 1, top + height - 1) == paper
            && (left + width >= screen.Width || screen.At(left + width + 1, top + height - 1) != paper) && screen.At(left + 40, top - 26) != paper;
    }
}
