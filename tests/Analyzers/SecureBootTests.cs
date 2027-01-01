using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>What tools/Sign makes for Secure Boot (#106), short of starting it, which the integration tests do.</summary>
public sealed class SecureBootTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dotos-secure-boot-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void EveryFileOfTheConfigurationGetsItsHash()
    {
        const string Config = "timeout: 0\n# boot():/not-this\n/dotOS\n    path: boot():/boot/x/kernel.elf\n    cmdline: a b\n    module_path: boot():/boot/x/initrd.tar\n";
        var hashed = SecureBoot.WithHashes(Config, path => Encoding.ASCII.GetBytes(path == "boot/x/kernel.elf" ? "abc" : ""));

        var lines = hashed.Split('\n');
        Assert.Equal("# boot():/not-this", lines[1]);
        Assert.StartsWith("    path: boot():/boot/x/kernel.elf#ba80a53f981c4d0d", lines[3], StringComparison.Ordinal);
        Assert.Equal("    cmdline: a b", lines[4]);
        Assert.StartsWith("    module_path: boot():/boot/x/initrd.tar#786a02f742015903", lines[5], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("path: boot():/boot/${ARCH}/kernel.elf")]
    [InlineData("path: boot():/kernel.elf#00")]
    public void APathThatCannotHaveOneHashIsRefused(string line) =>
        Assert.Throws<InvalidDataException>(() => SecureBoot.WithHashes(line, _ => []));

    [Fact]
    public void ALoaderWithoutTheOnePlaceForTheHashIsRefused()
    {
        var mark = "++CONFIG_B2SUM_SIGNATURE++" + new string('0', 128);
        Assert.Throws<InvalidDataException>(() => SecureBoot.ForConfig("nothing"u8.ToArray(), []));
        Assert.Throws<InvalidDataException>(() => SecureBoot.ForConfig(Encoding.ASCII.GetBytes(mark + mark), []));
        Assert.Throws<InvalidDataException>(() => SecureBoot.ForConfig(Encoding.ASCII.GetBytes(mark[..^1]), []));

        var made = Encoding.ASCII.GetString(SecureBoot.ForConfig(Encoding.ASCII.GetBytes("a" + mark + "b"), "abc"u8.ToArray()));
        Assert.Equal("a++CONFIG_B2SUM_SIGNATURE++" + SecureBoot.Blake2bHex("abc"u8) + "b", made);
    }

    [Fact]
    public void TheKeyIsKeptAndItsOwnersAlone()
    {
        SecureBoot.EnsureKey(_directory);
        var key = File.ReadAllText(Path.Combine(_directory, SecureBoot.PrivateKeyFile));
        var certificate = SecureBoot.Certificate(_directory);
        SecureBoot.EnsureKey(_directory);

        Assert.Equal(key, File.ReadAllText(Path.Combine(_directory, SecureBoot.PrivateKeyFile)));
        Assert.Equal(certificate, SecureBoot.Certificate(_directory));
        Assert.DoesNotContain("PRIVATE", Encoding.Latin1.GetString(certificate), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_directory, SecureBoot.PrivateKeyFile)));
    }

    /// <summary>sbsigntool's judgement of a file that we signed, and of the same with one byte changed.</summary>
    [Fact]
    public void AnotherToolAcceptsTheSignature()
    {
        Assert.SkipUnless(OnPath("sbverify"), "sbverify (sbsigntool) is not installed");
        SecureBoot.EnsureKey(_directory);
        using var key = SecureBoot.LoadKey(_directory);
        using var certificate = X509CertificateLoader.LoadCertificate(SecureBoot.Certificate(_directory));
        var pem = Path.Combine(_directory, "certificate.pem");
        File.WriteAllText(pem, certificate.ExportCertificatePem());

        var signed = Authenticode.Sign(SmallProgram(), certificate, key);
        Assert.Equal(0, Verify(pem, signed));
        signed[0x210] ^= 1;
        Assert.NotEqual(0, Verify(pem, signed));
    }

    [Fact]
    public void ASignedFileOrOneWithAGapIsRefused()
    {
        SecureBoot.EnsureKey(_directory);
        using var key = SecureBoot.LoadKey(_directory);
        using var certificate = X509CertificateLoader.LoadCertificate(SecureBoot.Certificate(_directory));
        Assert.Throws<InvalidDataException>(() => Authenticode.Sign(Authenticode.Sign(SmallProgram(), certificate, key), certificate, key));
        Assert.Throws<InvalidDataException>(() => Authenticode.Sign(SmallProgram(gap: 0x200), certificate, key));
        Assert.Throws<InvalidDataException>(() => Authenticode.Sign(new byte[1024], certificate, key));
    }

    [Fact]
    public void OnlyAnEmptyStoreOfTheRightKindTakesTheCertificate()
    {
        Assert.Throws<InvalidDataException>(() => FirmwareVariables.WithCertificate(new byte[4096], [1, 2, 3]));

        var store = new byte[4096];
        Array.Fill(store, (byte)0xFF);
        store[48] = 72;
        store[49] = 0;
        new Guid("aaf32c78-947b-439a-a180-2e144ec37792").TryWriteBytes(store.AsSpan(72));
        BitConverter.TryWriteBytes(store.AsSpan(88), 2048);
        var filled = FirmwareVariables.WithCertificate(store, [1, 2, 3]);
        var text = Encoding.Unicode.GetString(filled, 72 + 28 + 60, 4);
        Assert.Equal("PK", text);
        // There is no telling what a second set would mean.
        Assert.Throws<InvalidDataException>(() => FirmwareVariables.WithCertificate(filled, new byte[1024]));
    }

    // A PE32+ file with one section, as small as the format allows.
    internal static byte[] SmallProgram(int gap = 0)
    {
        var file = new byte[0x400 + gap];
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        void U16(int at, int value) => BitConverter.TryWriteBytes(file.AsSpan(at), (ushort)value);
        void U32(int at, int value) => BitConverter.TryWriteBytes(file.AsSpan(at), value);
        U32(0x3C, 0x80);
        U32(0x80, 0x4550);
        U16(0x84, 0x8664);
        U16(0x86, 1);               // sections
        U16(0x94, 240);             // the optional header's size
        U16(0x96, 0x22);
        const int Optional = 0x98;
        U16(Optional, 0x20B);
        U32(Optional + 16, 0x1000);
        U32(Optional + 32, 0x1000);
        U32(Optional + 36, 0x200);
        U32(Optional + 56, 0x2000);
        U32(Optional + 60, 0x200);  // the headers' size
        U16(Optional + 68, 10);     // an EFI application
        U32(Optional + 108, 16);
        const int Section = Optional + 240;
        ".text"u8.CopyTo(file.AsSpan(Section));
        U32(Section + 8, 0x200);
        U32(Section + 12, 0x1000);
        U32(Section + 16, 0x200);
        U32(Section + 20, 0x200 + gap);
        U32(Section + 36, 0x60000020);
        return file;
    }

    private int Verify(string certificate, byte[] file)
    {
        var path = Path.Combine(_directory, "signed.efi");
        File.WriteAllBytes(path, file);
        using var process = Process.Start(new ProcessStartInfo("sbverify", ["--cert", certificate, path]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    private static bool OnPath(string executable) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(directory => directory.Length > 0 && File.Exists(Path.Combine(directory, executable)));
}
