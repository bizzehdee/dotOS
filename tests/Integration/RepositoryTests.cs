using System.Security.Cryptography;
using System.Text;
using DotOS.Tests.Analyzers.Tls;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Package repositories (#92) on the image that people start: a repository on the host over HTTPS, an app installed from it by name, the app and a driver updated after a
/// new index, and everything that the server could try refused.
/// </summary>
public sealed class RepositoryTests
{
    private const string Host = "10.0.2.2";                 // this machine, as QEMU's network has it
    private const string Prompt = "(dk> )?";
    private const string App = "package-app";
    private const string Driver = "virtio-console";

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task AppsAndDriversAreInstalledAndUpdated(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-repository-{Guid.NewGuid():N}")).FullName;
        var now = DateTimeOffset.UtcNow;
        using var root = new TestAuthority.Request("CN=Test Root") { Key = ECDsa.Create(ECCurve.NamedCurves.nistP384), IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(null);
        using var certificate = new TestAuthority.Request("CN=x") { Addresses = [Host], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(root);
        await using var server = new WebServer(certificate, root);
        await using var plain = new WebServer(null, null);
        plain.Files["/root.pem"] = Encoding.ASCII.GetBytes(root.Certificate.ExportCertificatePem());
        var packages = new[] { $"{App}-1.0.0", $"{App}-1.1.0", $"{Driver}-0.2.0", "pci-9.0.0" }.ToDictionary(name => name + ".dkpkg", Read);
        foreach (var (name, package) in packages)
            server.Files["/main/" + name] = package;
        var first = Index(1, now.AddDays(1), $"{App}-1.0.0");
        server.Files["/main/index"] = first;
        try
        {
            var system = Path.Combine(directory, "disk.img");
            File.Copy(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "disk.img")), system);
            await using var qemu = Qemu.StartTestImage(arch, image: system, interactive: true, qemuArguments:
                [.. CapabilityTests.FourCpus, "-netdev", "user,id=net0", "-device", "virtio-net-pci-non-transitional,netdev=net0"]);
            var shell = new TypedShell(qemu, arch);
            await shell.SeeAsync("user init: the system is up");
            await shell.SeeAsync("user filesystem: \\S+ is mounted at /, fat32 'DOTOS'");
            await shell.AskAsync("net", ".*10\\.0\\.2\\.15.*");
            await shell.AskAsync("pkg update", Prompt + "there is no repository; .*");
            await shell.AskAsync("app allow fetch network-local", Prompt + "fetch: network-local: yes");
            await shell.AskAsync($"fetch http://{Host}:{plain.Port}/root.pem /Home", Prompt + "(saved /Home/root.pem|/Home/root.pem is there already)", 60);
            await shell.AskAsync("trust add /Home/root.pem", Prompt + "(apps believe Test Root from now on|.* it is there already)");

            var address = $"https://{Host}:{server.Port}/main/";
            await shell.AskAsync($"pkg repo add http://{Host}:{plain.Port}/main", Prompt + "an address of a repository is like .*");
            await shell.AskAsync($"pkg repo add {address}", Prompt + $"(added {address}; .*|{address} is there already)");
            await shell.AskAsync($"pkg install {App}", Prompt + $"({App} 1.0.0 is installed already|installed {App} 1.0.0 from main)", 90);
            await shell.AskAsync("pkg update", Prompt + "everything is up to date", 60);
            await shell.AskAsync("pkg repo list", Prompt + $"{address} main");

            // A new index, with a driver that the system has on its disk and one that is part of it.
            server.Files["/main/index"] = Index(2, now.AddDays(1), [.. packages.Keys.Select(Path.GetFileNameWithoutExtension)!]);
            await shell.AskAsync("pkg available", Prompt + $"{App} 1.1.0, in main; 1.0.0 is installed, and pkg update gets this one", 60);
            await shell.SeeAsync(Prompt + "pci 9.0.0, a driver, in main; .* is part of the system");
            // A package that the same key signed, but not the one that the index has.
            server.Files[$"/main/{App}-1.1.0.dkpkg"] = [.. packages[$"{App}-1.0.0.dkpkg"]];
            await shell.AskAsync("pkg update", Prompt + "1 could not be updated", 120);
            await shell.SeeAsync(Prompt + $"{App} 1.1.0 was not installed: it is not the package that the repository's index has");
            await shell.SeeAsync(Prompt + $"updated {Driver} from \\S+ to 0.2.0; drv reload {Driver} puts it to use");
            server.Files[$"/main/{App}-1.1.0.dkpkg"] = packages[$"{App}-1.1.0.dkpkg"];
            await shell.AskAsync("pkg update", Prompt + $"(updated {App} from 1.0.0 to 1.1.0|everything is up to date)", 90);
            await shell.AskAsync("pkg list", Prompt + $"{App} 1.1.0, and 1.0.0 to roll back to");
            await shell.AskAsync($"run {App}", $"user {App}: .*", 60);

            // What a server could try.
            server.Files["/main/index"] = first;
            await shell.AskAsync("pkg update", Prompt + $"{address} is not used: its index is an older one: number 1, after 2", 60);
            server.Files["/main/index"] = Index(3, now.AddMinutes(-1));
            await shell.AskAsync("pkg update", Prompt + $"{address} is not used: its index has expired; .*", 60);
            var changed = Index(3, now.AddDays(1));
            changed[^100] ^= 1;
            server.Files["/main/index"] = changed;
            await shell.AskAsync("pkg update", Prompt + $"{address} is not used: its signature .*", 60);
            server.Files["/main/index"] = new byte[300_000];
            await shell.AskAsync("pkg update", Prompt + "fetch: it is longer than it should be", 60);
            await shell.AskAsync($"pkg repo remove {address}", Prompt + "(removed; .*|there is no such repository; .*)");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        byte[] Index(uint number, DateTimeOffset expires, params string[] names) =>
            Packager.Index("main", number, expires, names.ToDictionary(name => name + ".dkpkg", name => packages[name + ".dkpkg"]), Signer.KeyDirectory());
    }

    private static byte[] Read(string name) => File.ReadAllBytes(RepositoryLayout.RequireBuilt(Path.Combine(RepositoryLayout.OutDirectory, "app-packages", name + ".dkpkg")));
}
