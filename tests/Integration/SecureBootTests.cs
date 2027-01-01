using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using DotOS.Tests.Integration.Infrastructure;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Integration;

/// <summary>
/// Secure Boot (#106), with firmware that knows our certificate only: a sealed image starts, and nothing on it that was changed does.
/// </summary>
public sealed class SecureBootTests
{
    private const string Partition = "@@1048576";       // dk_esp_offset_bytes in build/lib/image.sh
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(60);

    // Limine stays where it is after a panic, whose text has no line's end, so it is read once the machine is stopped.
    private static readonly TimeSpan PanicTime = TimeSpan.FromSeconds(60);

    private const string Rejected = "BdsDxe: failed to load .*Access Denied";

    private static string SealedImage => Path.Combine(RepositoryLayout.OutDirectory, "disk-test-sealed.img");

    [Theory]
    [InlineData("x64", true)]
    [InlineData("arm64", true)]
    [InlineData("x64", false)]
    [InlineData("arm64", false)]
    [InlineData("riscv64", false)]
    public async Task ASealedImageStarts(string arch, bool secureBoot)
    {
        var image = Copy(SealedImage);
        try
        {
            await using var qemu = Qemu.StartTestImage(arch, image: image, secureBoot: secureBoot);
            var result = await qemu.WaitAsync(Qemu.BootTimeout, TestContext.Current.CancellationToken);
            Assert.True(result.ExitCode == Qemu.SuccessExitCode, $"{arch}: expected exit {Qemu.SuccessExitCode}.\n{result.Transcript}");
        }
        finally
        {
            File.Delete(image);
        }
    }

    [Theory]
    [InlineData("x64", "x86-64", "BOOTX64.EFI")]
    [InlineData("arm64", "aarch64", "BOOTAA64.EFI")]
    public async Task NothingThatWasChangedStarts(string arch, string limineArch, string loader)
    {
        await Refused(arch, "a loader with another byte", $"EFI/BOOT/{loader}", OneByte, Rejected);
        await Refused(arch, "a loader without a signature", $"EFI/BOOT/{loader}", _ => Unsigned(loader), Rejected);
        await Refused(arch, "a loader that another key signed", $"EFI/BOOT/{loader}", _ => SignedByAnother(loader), Rejected);
        await Refused(arch, "another limine.conf", "EFI/BOOT/limine.conf", OneByte, "PANIC: .*CHECKSUM MISMATCH FOR CONFIG FILE");
        await Refused(arch, "another kernel", $"EFI/dotOS/image/{limineArch}/kernel.elf", OneByte, "PANIC: .*[Hh]ash");
        await Refused(arch, "another initrd", $"EFI/dotOS/image/{limineArch}/initrd.tar", OneByte, "PANIC: .*[Hh]ash");
    }

    private static async Task Refused(string arch, string what, string path, Func<byte[], byte[]> change, string refusal)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var image = Copy(SealedImage);
        var file = image + ".file";
        try
        {
            await Mcopy("-n", "-i", image + Partition, "::/" + path, file);
            File.WriteAllBytes(file, change(File.ReadAllBytes(file)));
            await Mcopy("-o", "-i", image + Partition, file, "::/" + path);

            await using var qemu = Qemu.StartTestImage(arch, image: image, secureBoot: true);
            string output;
            if (refusal == Rejected)
            {
                await qemu.WaitForLineAsync(".*" + refusal + ".*", Qemu.BootTimeout, cancellation);
                output = qemu.OutputSoFar;
            }
            else
            {
                // Each letter comes with codes that place it.
                output = Regex.Replace((await qemu.WaitAsync(PanicTime, cancellation)).StandardOutput, @"\x1b\[[0-9;=?]*[A-Za-z]", "");
            }

            Assert.True(Regex.IsMatch(output, refusal), $"{arch}, {what}: no refusal.\n{output}");
            Assert.False(output.Contains("Hello from C#", StringComparison.Ordinal), $"{arch}, {what}: the kernel ran.\n{output}");
        }
        finally
        {
            File.Delete(image);
            File.Delete(file);
        }
    }

    private static byte[] OneByte(byte[] content)
    {
        content[content.Length / 2] ^= 1;
        return content;
    }

    private static byte[] Unsigned(string loader) => File.ReadAllBytes(Path.Combine(RepositoryLayout.OutDirectory, "esp", "EFI", "BOOT", loader));

    private static byte[] SignedByAnother(string loader)
    {
        var directory = Directory.CreateTempSubdirectory("dotos-key-").FullName;
        try
        {
            SecureBoot.EnsureKey(directory);
            using var key = SecureBoot.LoadKey(directory);
            using var certificate = X509CertificateLoader.LoadCertificate(SecureBoot.Certificate(directory));
            return Authenticode.Sign(Unsigned(loader), certificate, key);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Copy(string image)
    {
        Assert.True(File.Exists(image), $"{image} is missing; run build/build.sh first");
        var copy = Path.Combine(RepositoryLayout.OutDirectory, $"test-secure-boot-{Guid.NewGuid():N}.img");
        File.Copy(image, copy);
        return copy;
    }

    private static async Task Mcopy(params string[] arguments)
    {
        var result = await ExternalProcess.RunAsync("mcopy", arguments, RepositoryLayout.RepositoryRoot, CopyTimeout, TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, $"mcopy failed.\n{result.Transcript}");
    }
}
