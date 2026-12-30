using System.Security.Cryptography;
using System.Text;
using DotOS.Tests.Analyzers.Tls;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>Software (#98) as a person uses it by mouse: an app from a repository over HTTPS is installed, updated, brought back to the version before and removed.</summary>
public sealed class SoftwareTests
{
    private const string Host = "10.0.2.2";                 // this machine, as QEMU's network has it
    private const string App = "package-app";
    private const string Says = "user software: says: ";
    private const string Prompt = "(dk> )?";

    // Where the buttons are, in a window at its first place.
    private static readonly (int X, int Y) s_look = (100, 386);
    private static readonly (int X, int Y) s_repositories = (260, 386);
    private static readonly (int X, int Y) s_first = (65, 353);
    private static readonly (int X, int Y) s_second = (235, 353);

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task ThePersonInstallsUpdatesAndRemovesAnApp(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-software-{Guid.NewGuid():N}")).FullName;
        var now = DateTimeOffset.UtcNow;
        using var root = new TestAuthority.Request("CN=Test Root") { Key = ECDsa.Create(ECCurve.NamedCurves.nistP384), IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(null);
        using var certificate = new TestAuthority.Request("CN=x") { Addresses = [Host], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(root);
        await using var server = new WebServer(certificate, root);
        await using var plain = new WebServer(null, null);
        plain.Files["/root.pem"] = Encoding.ASCII.GetBytes(root.Certificate.ExportCertificatePem());
        foreach (var version in (string[])["1.0.0", "1.1.0"])
            server.Files[$"/main/{App}-{version}.dkpkg"] = Read(version);
        server.Files["/main/index"] = Index(1, "1.0.0");
        try
        {
            var disk = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), disk);
            await using var person = await PersonAtScreen.StartAsync(arch, "", disk, "-netdev", "user,id=net0", "-device", "virtio-net-pci-non-transitional,netdev=net0");
            var shell = person.Shell;
            await shell.SeeAsync("user desktop: is there");
            await shell.AskAsync("net", ".*10\\.0\\.2\\.15.*");
            await shell.AskAsync("app allow fetch network-local", Prompt + "fetch: network-local: yes");
            await shell.AskAsync($"fetch http://{Host}:{plain.Port}/root.pem /Home", Prompt + "(saved /Home/root.pem|/Home/root.pem is there already)", 60);
            await shell.AskAsync("trust add /Home/root.pem", Prompt + "(apps believe Test Root from now on|.* it is there already)");
            var address = $"https://{Host}:{server.Port}/main/";
            await shell.AskAsync($"pkg repo add {address}", Prompt + $"(added {address}; .*|{address} is there already)");

            // The launcher's third button in the first row below its list.
            var height = (await person.LookAsync()).Height;
            await person.PressAsync("meta_l");
            await person.SeeAsync(screen => screen.At(2, height - 38) == (0x20, 0x24, 0x2B), "the launcher");
            await person.ClickAtAsync(223, height - 36 - 86);
            await shell.SeeAsync("user software: holds endpoint\\(send\\) - endpoint\\(send\\) - endpoint\\(send\\) endpoint\\(send\\)");
            await shell.SeeAsync("user software: is open");
            await shell.SeeAsync(Says);

            await ClickAsync(s_look, "There is no update\\.");
            await ClickAsync(s_first, $"{App} 1\\.0\\.0 is installed\\.");
            server.Files["/main/index"] = Index(2, "1.1.0");
            await ClickAsync(s_look, "There is one update\\.");
            await ClickAsync(s_first, $"{App} 1\\.1\\.0 is installed\\.");
            await shell.AskAsync("pkg list", Prompt + $"{App} 1.1.0, and 1.0.0 to roll back to");
            await ClickAsync(s_first, $"{App} is 1\\.0\\.0 again\\.");
            await shell.AskAsync("pkg list", Prompt + $"{App} 1.0.0, and 1.1.0 to roll back to");

            // It asks first. Below the question are three buttons, of which the last takes the data along.
            await ClickAtAsync(s_second);
            await ClickAsync((450, 90), $"{App} and its data are removed\\.");
            await shell.AskAsync("pkg list", Prompt + "no app is installed");

            // The repository, too: the only one in its list, and the button at the look's place.
            await ClickAtAsync(s_repositories);
            await ClickAtAsync((100, 75));
            await ClickAsync((65, 386), "It is removed\\. .*");
            await shell.AskAsync("pkg repo list", Prompt + "there is no repository");

            // It ends with its window (#99), whose close button is in its frame, and starts again when it is opened again.
            Assert.Equal(1, person.Qemu.CountLines("user init: started software"));
            await person.PressAsync("alt", "f4");
            await person.SeeAsync(screen => screen.At(s_look.X + 32, s_look.Y + 32) != (0xE3, 0xE6, 0xEB), "no window");
            await shell.AskAsync("memory", "left for more programs: .*");
            await person.PressAsync("meta_l");
            await person.SeeAsync(screen => screen.At(2, height - 38) == (0x20, 0x24, 0x2B), "the launcher");
            await person.ClickAtAsync(223, height - 36 - 86);
            await shell.SeeAsync("user software: is open", 2);
            Assert.DoesNotContain("panic: ", person.Qemu.OutputSoFar);

            async Task ClickAsync((int X, int Y) at, string says)
            {
                var before = person.Qemu.CountLines(Says + says);
                await ClickAtAsync(at);
                Assert.True(await person.Qemu.WaitForLinesAsync(Says + says, before + 1, TimeSpan.FromSeconds(90), TestContext.Current.CancellationToken),
                    await person.DescribeAsync(says));
                // The window shows it a moment later.
                await Task.Delay(1000, TestContext.Current.CancellationToken);
            }

            async Task ClickAtAsync((int X, int Y) at)
            {
                await person.ClickAtAsync(at.X, at.Y);
                await Task.Delay(1000, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        byte[] Index(uint number, string version) =>
            Packager.Index("main", number, now.AddDays(1), new Dictionary<string, byte[]> { [$"{App}-{version}.dkpkg"] = Read(version) }, Signer.KeyDirectory());
    }

    private static byte[] Read(string version) =>
        File.ReadAllBytes(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "app-packages", $"{App}-{version}.dkpkg")));
}
