using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>The permissions of apps (#213) as the owner uses them at the shell: an app that runs loses what is taken away, and what it was allowed stays over a restart.</summary>
public sealed class PermissionTests
{
    private const string App = "user permission-app: ";
    private const string Asked = ".*May machines on the local network connect to the app permission-app, at TCP 7100\\? \\(y/n, or o for only this time\\) .*";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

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
                await shell.AskAsync("run permission-app", App + "time yes, console yes, windows yes, network yes", 60);
                await shell.AskAsync("app permissions permission-app", "  windows: yes   \\(show windows\\)");
                await shell.SeeAsync("  listen: asks first .*");

                // While it runs, one after the other.
                await shell.AskAsync("app deny permission-app console", App + "time yes, console not allowed, windows yes, network yes");
                await shell.AskAsync("app deny permission-app windows", App + "time yes, console not allowed, windows not allowed, network yes");
                await shell.AskAsync("net block permission-app", App + "time yes, console not allowed, windows not allowed, network not allowed");
                await shell.AskAsync("app deny permission-app time", App + "time not allowed, console not allowed, windows not allowed, network not allowed");
                // And back.
                await shell.AskAsync("app allow permission-app console", App + "time not allowed, console yes, windows not allowed, network not allowed");
                await shell.AskAsync("app allow permission-app time", App + "time yes, console yes, windows not allowed, network not allowed");
                await shell.AskAsync("net unblock permission-app", App + "time yes, console yes, windows not allowed, network yes");
                await shell.AskAsync("app allow permission-app windows", App + "time yes, console yes, windows yes, network yes");

                // Only this time is over with the run. A yes is not.
                foreach (var answer in new[] { "o", "y" })
                {
                    await shell.AskAsync("run permission-app listen", App + "asks to listen", 60);
                    await person.SeeAsync(DesktopTests.CanAnswer, "the question");
                    await shell.AskAsync(answer, App + "listens: yes");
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
                Assert.Equal(0, person.Qemu.CountLines(Asked));
                Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
