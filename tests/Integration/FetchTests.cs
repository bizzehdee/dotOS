using System.Security.Cryptography;
using System.Text;
using DotOS.Tests.Analyzers.Tls;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// The shell's fetch and trust (#93) on the image that people start: files over HTTP and HTTPS from servers on the host, whose authority the owner adds. What was
/// fetched is on the disk byte for byte.
/// </summary>
public sealed class FetchTests
{
    private const string Host = "10.0.2.2";                 // this machine, as QEMU's network has it
    private const string Prompt = "(dk> )?";
    private const int Bytes = 300_001;

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task FilesComeOverHttpAndHttps(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var cancellation = TestContext.Current.CancellationToken;
        var directory = Directory.CreateDirectory(Path.Combine(RepositoryLayout.OutDirectory, $"test-fetch-{Guid.NewGuid():N}")).FullName;
        var now = DateTimeOffset.UtcNow;
        using var root = new TestAuthority.Request("CN=Test Root") { Key = ECDsa.Create(ECCurve.NamedCurves.nistP384), IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(null);
        using var middle = new TestAuthority.Request("CN=Test Middle") { Key = RSA.Create(2048), IsAuthority = true, From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(root);
        using var right = new TestAuthority.Request("CN=x") { Addresses = [Host], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(middle);
        using var wrong = new TestAuthority.Request("CN=x") { Names = ["www.example.org"], From = now.AddDays(-1), Until = now.AddDays(30) }.Sign(middle);
        await using var secure = new WebServer(right, middle);
        await using var another = new WebServer(wrong, middle);
        await using var plain = new WebServer(null, null);
        var data = FatImage.Pattern(Bytes);
        plain.Files["/root.pem"] = Encoding.ASCII.GetBytes(root.Certificate.ExportCertificatePem());
        plain.Files["/moved"] = Encoding.ASCII.GetBytes($"-> https://{Host}:{secure.Port}/words.txt");
        secure.Files["/file.bin"] = data;
        secure.Files["/words.txt"] = "the first line\nand \u001B[2Jthe last"u8.ToArray();
        secure.Files["/down"] = Encoding.ASCII.GetBytes($"-> http://{Host}:{plain.Port}/root.pem");
        another.Files["/words.txt"] = secure.Files["/words.txt"];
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

            // Over HTTP, and then the authority that it brought is added: until that nobody knows it.
            // The owner is asked first (#223), and only about where this is.
            // The line of the question is there once it is answered, and in its first second it takes no answer: this one is given until one counts.
            await qemu.WriteInputAsync($"fetch http://{Host}:{plain.Port}/root.pem /Home\r");
            await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            await shell.AskAsync("no", Prompt + "fetch: it may not use that part of the network; see app permissions fetch");
            Assert.Equal(1, qemu.CountLines(".*May the app fetch talk to .*"));
            Assert.Equal(1, qemu.CountLines(".*May the app fetch talk to the local network\\? \\(y/n, or o for only this time\\) no"));
            await shell.AskAsync("app permissions fetch", "  network-local: no .*");
            await shell.SeeAsync("  network-internet: asks first .*");
            await shell.AskAsync("app allow fetch network-local", Prompt + "fetch: network-local: yes");
            await shell.AskAsync($"fetch http://{Host}:{plain.Port}/root.pem /Home", Prompt + "(saved /Home/root.pem|/Home/root.pem is there already)", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/words.txt", Prompt + $"fetch: {Host} has a certificate of an authority that is not trusted", 60);
            await shell.AskAsync("trust add /Home/root.pem", Prompt + "(apps believe Test Root from now on|.* it is there already)");
            await shell.AskAsync("trust list", Prompt + "[0-9a-f]{16}  Test Root \\(added\\)");

            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/words.txt", Prompt + "and \\?\\[2Jthe last", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/file.bin /Home/file.bin", Prompt + "(saved /Home/file.bin|/Home/file.bin is there already)", 60);
            await shell.AskAsync($"fetch http://{Host}:{plain.Port}/moved", Prompt + "and \\?\\[2Jthe last", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/down", Prompt + $"fetch: {Host} sends on to an address that is not followed", 60);
            await shell.AskAsync($"fetch https://{Host}:{secure.Port}/nothing", Prompt + $"fetch: {Host} answered with status 404", 60);
            await shell.AskAsync($"fetch https://{Host}:{another.Port}/words.txt", Prompt + $"fetch: {Host} has a certificate for another name", 60);
            await shell.AskAsync($"fetch https://{Host}:{plain.Port}/words.txt", Prompt + $"fetch: {Host} .*", 60);
            await shell.AskAsync("shutdown", "user power: turning the machine off: asked for at the shell");
            var result = await qemu.WaitAsync(Qemu.BootTimeout, cancellation);
            Assert.False(result.TimedOut, $"{arch}: the machine did not turn off.\n{result.Transcript}");

            var volume = Path.Combine(directory, "system.fat");
            await SystemDisk.ExtractAsync(system, SystemDisk.FirstSector, SystemDisk.PeopleSectors, volume, cancellation);
            await FatImage.RunAsync(directory, cancellation, "mcopy", "-s", "-n", "-i", volume, "::/Home", directory);
            Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(directory, "Home", "file.bin"), cancellation));
            Assert.Equal(plain.Files["/root.pem"], await File.ReadAllBytesAsync(Path.Combine(directory, "Home", "root.pem"), cancellation));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
