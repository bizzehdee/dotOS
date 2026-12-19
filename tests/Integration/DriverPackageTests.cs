using System.Formats.Tar;
using DotKernel.Drivers;
using DotKernel.Tests.Integration.Infrastructure;
using DotKernel.Tools.Sign;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The driver package format (#50) as build.sh produces it: the boot-start test driver lands in each architecture's
/// initrd as drivers/test-driver/, with a manifest written from its attributes that parses, names that architecture and
/// the current driver ABI, and a signature that binds the ELF and the manifest and verifies with the build key.
/// </summary>
public sealed class DriverPackageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dk-driver-package-" + Guid.NewGuid().ToString("N"));

    public static TheoryData<string> Architectures => ["x64", "arm64", "riscv64"];

    public DriverPackageTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [MemberData(nameof(Architectures))]
    public async Task TheTestDriversPackageIsInTheInitrdAndSigned(string arch)
    {
        _ = RepositoryLayout.KernelImage(arch);
        var members = new Dictionary<string, string>();
        await using (var initrd = File.OpenRead(Path.Combine(RepositoryLayout.OutDirectory, arch, "initrd.tar")))
        {
            var reader = new TarReader(initrd);
            while (await reader.GetNextEntryAsync(cancellationToken: TestContext.Current.CancellationToken) is { } entry)
            {
                if (!entry.Name.StartsWith("drivers/", StringComparison.Ordinal))
                    continue;
                var path = Path.Combine(_directory, entry.Name.Replace('/', '_'));
                await entry.ExtractToFileAsync(path, overwrite: false, TestContext.Current.CancellationToken);
                members[entry.Name] = path;
            }
        }

        string[] expected = ["drivers/test-driver/driver.elf", "drivers/test-driver/driver.elf.sig", "drivers/test-driver/driver.manifest"];
        Assert.Equal(expected, members.Keys.Order(StringComparer.Ordinal).ToArray());

        Assert.True(DriverManifest.TryParse(File.ReadAllText(members[expected[2]]), out var manifest, out var error), error);
        Assert.Equal("test-driver", manifest.Name);
        Assert.Equal([arch], manifest.Architectures);
        Assert.True(DriverAbi.Accepts(manifest.Abi), $"{arch}: ABI {manifest.Abi}");
        Assert.True(manifest.BootStart);
        Assert.Contains("dt:dotkernel,test-device", manifest.Matches);

        var publicKey = File.ReadAllText(Path.Combine(RepositoryLayout.OutDirectory, arch, "user", "dotkernel-build.pub"));
        var record = File.ReadAllText(members[expected[1]]);
        Assert.Null(Signer.VerificationFailure(members[expected[0]], record, publicKey, members[expected[2]]));
        Assert.NotNull(Signer.VerificationFailure(members[expected[0]], record, publicKey));
    }
}
