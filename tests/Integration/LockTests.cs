using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The screen lock and the trusted prompt on the desktop (#98), as a person uses them: a PIN is set, a wrong one does not open, and neither a Display that was killed nor a
/// machine that was started again is open. What is typed there is in no log and in no window.
/// </summary>
public sealed class LockTests
{
    private const string Pin = "hunter-seven";
    private const string App = "user gui-app: ";
    private const string Ask = "Type your PIN";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonAtTheMachineLocksIt(string arch)
    {
        await using var person = await PersonAtScreen.StartAsync(arch, "desktop");
        var shell = person.Shell;
        await shell.SeeAsync("user desktop: is there");
        await SeeNoCoverAsync(person);

        // Allowed by keyboard, and then by mouse. Each stands for the machine's time, so there is one of each kind.
        await person.OpenGuiAppAsync();
        await SetAsync(person);

        await person.PressAsync("meta_l", "l");
        await SeeAsync(person, Ask);
        await person.TypeLineAsync("hunter-eight");
        await SeeAsync(person, "That is not right.");
        await shell.SeeAsync("user display: the PIN was wrong");

        // Nobody answers a prompt at the locked screen, nor reads it there.
        var asked = DeployTests.DeployAsync(person.Port, "package-app-1.0.0.dkpkg");
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await SeeAsync(person, Ask);
        await person.TypeLineAsync(Pin);
        await person.SeeAsync(DesktopTests.CanAnswer, "the prompt behind the lock");
        var (x, y) = Place(await person.LookAsync(), "  Allow");
        await person.ClickAtAsync(x, y);
        var (isInstalled, text) = await asked;
        Assert.True(isInstalled, $"{arch}: {text}\n{person.Qemu.OutputSoFar}");

        // A Display that ends does not open it. The third end of the shell takes it along.
        await person.PressAsync("meta_l", "l");
        await SeeAsync(person, Ask);
        await shell.AskAsync("exit", "user init: restarted shell");
        await shell.AskAsync("exit", "user init: restarted desktop");
        await shell.AskAsync("exit", "user init: restarted display");
        await shell.SeeAsync(PersonAtScreen.Showing, 2);
        await SeeAsync(person, Ask);
        await person.TypeLineAsync(Pin);
        await SeeNoCoverAsync(person);

        Assert.DoesNotContain(Pin, person.Qemu.OutputSoFar);
        Assert.Equal(0, person.Qemu.CountLines(App + "added .*"));
        Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
    }

    /// <summary>#109: the lock is on the screen before the machine is asleep, so that nobody sees anything else when it wakes.</summary>
    [Fact]
    public async Task ItIsLockedBeforeTheMachineSleeps()
    {
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-lock-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            await using var person = await PersonAtScreen.StartAsync("x64", image: disk, more: ["-global", "ICH9-LPC.disable_s3=0"]);
            await SeeNoCoverAsync(person);
            for (var i = 1; i <= 2; i++)
            {
                await person.Qemu.WriteInputAsync("power suspend\r");
                await person.Qmp.WakeWhenAsleepAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken, async () =>
                {
                    // There is no PIN the first time.
                    var isAsked = ScreenText.Lines(await person.LookAsync()).Any(line => line.Contains(Ask, StringComparison.Ordinal));
                    Assert.Equal(i == 2, isAsked);
                });
                await person.Shell.SeeAsync("(dk> )?the machine is awake again", i);
                if (i == 1)
                    await SetAsync(person);
            }

            await SeeAsync(person, Ask);
            await person.TypeLineAsync(Pin);
            await SeeNoCoverAsync(person);
            Assert.DoesNotContain(Pin, person.Qemu.OutputSoFar);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ItIsLockedWhenItIsStartedAgain(string arch)
    {
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-lock-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            await using (var person = await PersonAtScreen.StartAsync(arch, image: disk))
            {
                await SeeNoCoverAsync(person);
                await SetAsync(person);
                await StopAsync(person);
            }

            await using (var person = await PersonAtScreen.StartAsync(arch, image: disk))
            {
                await SeeAsync(person, Ask);
                await person.TypeLineAsync(Pin);
                await SeeNoCoverAsync(person);
                // And away with it.
                await OpenChangeAsync(person);
                await SeeAsync(person, "that is set now");
                await person.TypeLineAsync(Pin);
                await SeeAsync(person, "Type a new PIN");
                await person.PressAsync("ret");
                await person.Shell.SeeAsync("user display: the lock was removed");
                await SeeNoCoverAsync(person);
                await StopAsync(person);
            }

            await using (var person = await PersonAtScreen.StartAsync(arch, image: disk))
                await SeeNoCoverAsync(person);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task SetAsync(PersonAtScreen person)
    {
        await person.PressAsync("meta_l", "l");
        await SeeAsync(person, "Choose a PIN");
        await person.TypeLineAsync(Pin);
        await SeeAsync(person, "Type it once more");
        await person.TypeLineAsync(Pin);
        await person.Shell.SeeAsync("user display: a lock was set");
        await SeeNoCoverAsync(person);
    }

    // The launcher's button beside the one that locks, above its last row.
    private static async Task OpenChangeAsync(PersonAtScreen person)
    {
        var height = (await person.LookAsync()).Height;
        await person.PressAsync("meta_l");
        await person.SeeAsync(screen => screen.At(2, height - 38) == (0x20, 0x24, 0x2B), "the launcher");
        await person.ClickAtAsync(130, height - 36 - 53);
    }

    private static async Task StopAsync(PersonAtScreen person)
    {
        await person.Shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
        var result = await person.Qemu.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.False(result.TimedOut, $"the machine did not stop.\n{result.Transcript}");
    }

    private static Task SeeAsync(PersonAtScreen person, string text) => person.SeeTextAsync(lines => lines.Any(line => line.Contains(text, StringComparison.Ordinal)), text);

    // The bar and nothing over it.
    private static Task SeeNoCoverAsync(PersonAtScreen person) => person.SeeAsync(screen => screen.At(screen.Width / 2, screen.Height - 5) == (0x20, 0x24, 0x2B), "the desktop without a cover");

    private static (int X, int Y) Place(Screen screen, string text)
    {
        var lines = ScreenText.Lines(screen);
        var row = Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));
        Assert.True(row >= 0, $"no '{text}' in\n{string.Join('\n', lines)}");
        return ((lines[row].IndexOf(text, StringComparison.Ordinal) + 3) * 8, row * 16 + 4);
    }
}
