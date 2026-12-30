using System.Security.Cryptography;
using DotOS.Tools.Sign;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// The signing tool (#45): the key is made once, owner-only, and never overwritten; a signature verifies, and any change to
/// the image, the record or the key is refused; only safe-built IL of a safe kind is signed.
/// </summary>
public sealed class SignerTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dk-sign-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void AKeyFromBeforeTheSystemHadItsNameIsUsedFromWhereItIs()
    {
        var old = Path.Combine(_directory, "dotkernel", "keys");
        var now = Path.Combine(_directory, "dotos", "keys");
        Assert.Equal(now, Signer.KeyDirectory(_directory));
        Signer.EnsureKey(old);
        Assert.Equal(old, Signer.KeyDirectory(_directory));
        Signer.EnsureKey(now);
        Assert.Equal(now, Signer.KeyDirectory(_directory));
    }

    [Fact]
    public void MakesAnOwnerOnlyP384KeyOnceAndNeverOverwritesIt()
    {
        var keys = Path.Combine(_directory, "keys");
        var first = Signer.EnsureKey(keys);
        var key = File.ReadAllText(Path.Combine(keys, Signer.PrivateKeyFile));
        Assert.Equal(first, Signer.EnsureKey(keys));
        Assert.Equal(key, File.ReadAllText(Path.Combine(keys, Signer.PrivateKeyFile)));
        using var loaded = ECDsa.Create();
        loaded.ImportFromPem(key);
        Assert.Equal(384, loaded.KeySize);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(keys, Signer.PrivateKeyFile)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(keys));
        }
    }

    [Fact]
    public void ASignatureVerifiesAndAnyChangeIsRefused()
    {
        var keys = Path.Combine(_directory, "keys");
        Signer.EnsureKey(keys);
        var publicKey = File.ReadAllText(Path.Combine(keys, Signer.PublicKeyFile));
        var image = Path.Combine(_directory, "app.elf");
        File.WriteAllBytes(image, RandomNumberGenerator.GetBytes(10_000));
        var record = Signer.Sign(image, "app", "App", keys);
        Assert.Null(Signer.VerificationFailure(image, record, publicKey));

        Assert.Equal("signed with another key", Signer.VerificationFailure(image, record, OtherPublicKey()));
        Assert.Equal("the signature does not match", Signer.VerificationFailure(image, record.Replace("name app", "name evil"), publicKey));
        Assert.Equal("the signature does not match", Signer.VerificationFailure(image, record.Replace("kind App", "kind Driver"), publicKey));
        Assert.Equal("not a signature record this tool reads", Signer.VerificationFailure(image, "garbage", publicKey));

        var bytes = File.ReadAllBytes(image);
        bytes[5000] ^= 1;
        File.WriteAllBytes(image, bytes);
        Assert.Equal("the image differs from the one signed", Signer.VerificationFailure(image, record, publicKey));
    }

    // #50: a driver's record also covers its manifest, so neither file can be swapped for another's.
    [Fact]
    public void ADriversSignatureBindsItsManifest()
    {
        var keys = Path.Combine(_directory, "keys");
        Signer.EnsureKey(keys);
        var publicKey = File.ReadAllText(Path.Combine(keys, Signer.PublicKeyFile));
        var image = Path.Combine(_directory, "driver.elf");
        var manifest = Path.Combine(_directory, "driver.manifest");
        File.WriteAllBytes(image, RandomNumberGenerator.GetBytes(10_000));
        File.WriteAllText(manifest, "name = test-driver\ncapabilities = mmio\n");
        var record = Signer.Sign(image, "test-driver", "Driver", keys, manifest);
        Assert.Contains("\nmanifest-sha384 ", record);
        Assert.Null(Signer.VerificationFailure(image, record, publicKey, manifest));

        Assert.Equal("the record covers a manifest, which was not given", Signer.VerificationFailure(image, record, publicKey));
        var plain = Signer.Sign(image, "test-driver", "Driver", keys);
        Assert.Equal("the record covers no manifest", Signer.VerificationFailure(image, plain, publicKey, manifest));

        File.WriteAllText(manifest, "name = test-driver\ncapabilities = mmio, dma\n");
        Assert.Equal("the manifest differs from the one signed", Signer.VerificationFailure(image, record, publicKey, manifest));
    }

    [Fact]
    public void SignsOnlySafeBuiltIlOfASafeKind()
    {
        var safe = Compile("safe", "public static class P { public static int Main() => 0; }", allowUnsafe: false);
        var unsafeBuilt = Compile("unsafe", "public static unsafe class P { public static int Main() { int x = 0; int* p = &x; return *p; } }", allowUnsafe: true);
        var usesUnsafe = Compile("uses", "public static class P { public static int Main() => System.Runtime.CompilerServices.Unsafe.SizeOf<int>(); }", allowUnsafe: false);

        Assert.Null(Signer.RefusalReason(safe, "Subsystem"));
        Assert.Null(Signer.RefusalReason(safe, "App"));
        Assert.Contains("not a safe project kind", Signer.RefusalReason(safe, "Test"));
        Assert.Contains("not a safe project kind", Signer.RefusalReason(safe, "TrustedCore"));
        Assert.Equal("the module was compiled with unsafe code enabled", Signer.RefusalReason(unsafeBuilt, "App"));
        Assert.Equal("the module refers to System.Runtime.CompilerServices.Unsafe", Signer.RefusalReason(usesUnsafe, "App"));
    }

    private string Compile(string name, string code, bool allowUnsafe)
    {
        Directory.CreateDirectory(_directory);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: allowUnsafe));
        var path = Path.Combine(_directory, name + ".dll");
        var result = compilation.Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return path;
    }

    private static string OtherPublicKey()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        return other.ExportSubjectPublicKeyInfoPem();
    }
}
