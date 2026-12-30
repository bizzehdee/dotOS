using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>The permissions of apps (#213) as the owner uses them at the shell: an app that runs loses what is taken away, and what it was allowed stays over a restart.</summary>
public sealed class PermissionTests
{
    private const string App = "user permission-app: ";
    private const string Asked = ".*May others on this machine or the local network connect to the app permission-app, at TCP 7100\\? \\(y/n, or o for only this time\\) .*";

    private const string Machine = "talk to other programs on this machine?";
    private const string Local = "talk to the local network?";
    private const string Listen = "connect to the app permission-app, at TCP 7100?";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    /// <summary>#227: an app that uses its files and those that apps share, while the owner changes what it may do with them.</summary>
    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheOwnerDecidesWhatAnAppDoesWithFiles(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-permissions-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            await using (var person = await PersonAtScreen.StartAsync(arch, "", disk))
            {
                var shell = person.Shell;
                await shell.SeeAsync("user desktop: is there");
                await person.Qemu.WriteInputAsync("run permission-app files\r");
                await AnswerAsync(person, "y", "read the files that apps share?");
                await AnswerAsync(person, "n", "change and delete the files that apps share?");
                await shell.SeeAsync(App + "own read yes write yes, shared read yes write not allowed");
                await shell.AskAsync("app permissions permission-app", "  data-read: always .*");
                await shell.SeeAsync("  data-write: yes .*");
                await shell.SeeAsync("  data-shared-read: yes .*");
                await shell.SeeAsync("  data-shared-write: no .*");

                await shell.AskAsync("app deny permission-app data-write", App + "own read yes write not allowed, shared read yes write not allowed");
                await shell.AskAsync("app deny permission-app data-read", "(dk> )?every app can read its own files; that cannot be changed");
                await shell.AskAsync("app deny permission-app data-shared-read", App + "own read yes write not allowed, shared not allowed");
                await shell.AskAsync("app allow permission-app data-shared-write", App + "own read yes write not allowed, shared read not allowed write yes");
                await shell.AskAsync("ls /Shared", "(dk> )?.*from-permission-app\\.txt.*");
                await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
                var result = await person.Qemu.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
                Assert.False(result.TimedOut, $"the machine did not stop.\n{result.Transcript}");
            }

            await using (var person = await PersonAtScreen.StartAsync(arch, "", disk))
            {
                await person.Shell.SeeAsync("user desktop: is there");
                await person.Shell.AskAsync("run permission-app files", App + "own read yes write not allowed, shared read not allowed write yes", 60);
                Assert.Equal(0, person.Qemu.CountLines(".*May .* permission-app.*"));
                Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task AnswerAsync(PersonAtScreen person, string answer, string question)
    {
        await person.SeeAsync(screen => DesktopTests.CanAnswer(screen) && string.Join(' ', ScreenText.Lines(screen).Select(line => line.Trim())).Contains(question, StringComparison.Ordinal), question);
        // By then the first second is over, in which nothing counts.
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await person.Qemu.WriteInputAsync(answer + "\r");
    }

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheOwnerDecidesWhatAnAppMayDo(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        // In the build's own directory: a system's temporary one can be in memory.
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-permissions-{Guid.NewGuid():N}")).FullName;
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            await using (var person = await PersonAtScreen.StartAsync(arch, "", disk))
            {
                var shell = person.Shell;
                await shell.SeeAsync("user permissions: holds endpoint\\(receive\\) endpoint\\(send\\) endpoint\\(send\\) endpoint\\(send\\) endpoint\\(send\\)");
                await shell.SeeAsync("user desktop: is there");
                // Each part of the network by itself (#223).
                await person.Qemu.WriteInputAsync("run permission-app\r");
                await AnswerAsync(person, "y", Machine);
                await AnswerAsync(person, "n", Local);
                await shell.SeeAsync(App + "time yes, console yes, windows yes, network yes");
                await shell.AskAsync("app permissions permission-app", "  gui: yes   \\(show windows\\)");
                await shell.SeeAsync("  network-machine: yes .*");
                await shell.SeeAsync("  network-local: no .*");
                await shell.SeeAsync("  listen: asks first .*");
                await shell.AskAsync("app allow permission-app network-local", "(dk> )?permission-app: network-local: yes");

                // While it runs, one after the other.
                await shell.AskAsync("app deny permission-app console", App + "time yes, console not allowed, windows yes, network yes");
                await shell.AskAsync("app deny permission-app gui", App + "time yes, console not allowed, windows not allowed, network yes");
                await shell.AskAsync("net block permission-app", App + "time yes, console not allowed, windows not allowed, network not allowed");
                await shell.AskAsync("app deny permission-app time", App + "time not allowed, console not allowed, windows not allowed, network not allowed");
                // And back.
                await shell.AskAsync("app allow permission-app console", App + "time not allowed, console yes, windows not allowed, network not allowed");
                await shell.AskAsync("app allow permission-app time", App + "time yes, console yes, windows not allowed, network not allowed");
                await person.Qemu.WriteInputAsync("net unblock permission-app\r");
                await AnswerAsync(person, "y", Machine);
                await AnswerAsync(person, "yes", Local);
                await shell.SeeAsync(App + "time yes, console yes, windows not allowed, network yes");
                await shell.AskAsync("app allow permission-app gui", App + "time yes, console yes, windows yes, network yes");

                // Only this time is over with the run. A yes is not.
                foreach (var answer in new[] { "o", "y" })
                {
                    await shell.AskAsync("run permission-app listen", App + "asks to listen", 60);
                    await AnswerAsync(person, answer, Listen);
                    await shell.SeeAsync(App + "listens: yes", answer == "o" ? 1 : 2);
                }

                Assert.Equal(2, person.Qemu.CountLines(Asked));
                await shell.AskAsync("run permission-app listen", App + "listens: yes", 60);

                // What is typed for one app is not for another (#216).
                await shell.AskAsync("run permission-app peek", ".*permission-app.*");
                await shell.AskAsync("run permission-app hold", App + "holds the keyboard");
                await shell.SeeAsync(App + "reached 0 sessions of others");

                await shell.AskAsync("app deny permission-app console", "(dk> )?permission-app: console: no");
                await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
                var result = await person.Qemu.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
                Assert.False(result.TimedOut, $"the machine did not stop.\n{result.Transcript}");
            }

            await using (var person = await PersonAtScreen.StartAsync(arch, "", disk))
            {
                var shell = person.Shell;
                await shell.SeeAsync("user desktop: is there");
                await shell.AskAsync("app permissions permission-app", "  console: no   .*");
                await shell.SeeAsync("  listen: yes   .*");
                await shell.AskAsync("run permission-app listen", App + "listens: yes", 60);
                await shell.AskAsync("run permission-app", App + "time yes, console not allowed, windows yes, network yes", 60);
                Assert.Equal(0, person.Qemu.CountLines(".*May .* permission-app.*"));
                Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
