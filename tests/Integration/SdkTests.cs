using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using DotKernel.Tests.Integration.Infrastructure;
using Xunit;

namespace DotKernel.Tests.Integration;

/// <summary>
/// The SDK (#47) as someone outside the tree uses it: the packages packed at a version of their own into a scratch
/// package source, restored into a scratch NuGet cache (the machine's own cache is read, never written), the templates
/// installed into a scratch template store, and every template created, built and tested; then the dk tool installed as a
/// local tool. Nothing here needs the network: every other package comes from the machine's NuGet cache.
/// </summary>
public sealed class SdkTests : IDisposable
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMinutes(10);
    private readonly string _scratch = Directory.CreateTempSubdirectory("dk-sdk-").FullName;

    [Fact]
    public async Task TemplatesBuildSafeCodeAndPassTheirHostTestsAndDkRuns()
    {
        var token = TestContext.Current.CancellationToken;
        var version = "0.8.0-test." + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var feed = Path.Combine(_scratch, "feed");
        var work = Directory.CreateDirectory(Path.Combine(_scratch, "work")).FullName;
        var hive = Path.Combine(_scratch, "hive");
        var environment = new Dictionary<string, string>
        {
            ["NUGET_PACKAGES"] = Path.Combine(_scratch, "nuget"),
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
        };

        await Succeed(Path.Combine(RepositoryLayout.RepositoryRoot, "build", "pack.sh"), ["--version", version, "--output", feed], RepositoryLayout.RepositoryRoot, environment);
        foreach (var package in new[] { "DotKernel.Sdk", "DotKernel.Sdk.Testing", "DotKernel.Templates", "DotKernel.Dk" })
            Assert.True(File.Exists(Path.Combine(feed, $"{package}.{version}.nupkg")), $"{package} was not packed");

        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } own ? own
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        await File.WriteAllTextAsync(Path.Combine(work, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="dotkernel" value="{feed}" />
                <add key="machine-cache" value="{cache}" />
              </packageSources>
            </configuration>
            """, token);

        await Succeed("dotnet", ["new", "install", Path.Combine(feed, $"DotKernel.Templates.{version}.nupkg"), "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-app", "-n", "Hello", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-library", "-n", "Greetings", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-driver", "-n", "Sample.Driver", "--debug:custom-hive", hive], work, environment);
        await Succeed("dotnet", ["new", "dk-subsystem", "-n", "Tally", "--debug:custom-hive", hive], work, environment);
        Assert.Contains(version, await File.ReadAllTextAsync(Path.Combine(work, "Hello", "global.json"), token));

        // A driver's name in its manifest is lower case, digits and dashes, made from the project's.
        Assert.Contains("[Driver(\"sample-driver\"", await File.ReadAllTextAsync(Path.Combine(work, "Sample.Driver", "Sample.Driver", "Program.cs"), token));

        // The crypto library (#108) in a program and in its host tests.
        await File.WriteAllTextAsync(Path.Combine(work, "Hello", "Hello", "Seal.cs"), """
            using System;
            using DotKernel.Crypto;

            namespace Hello
            {
                public static class Seal
                {
                    public static bool IsWhole(byte[] key, byte[] data) => HmacSha512.Verifies(key, data, HmacSha512.Tag(key, data)) && Sha256.Hash(data).Length == 32;

                    public static bool IsSigned(string pem, byte[] data, byte[] signature) => P384PublicKey.FromPem(pem) is { } key && key.Verifies(data, signature);
                }
            }
            """, token);
        await File.WriteAllTextAsync(Path.Combine(work, "Hello", "Hello.Tests", "SealTests.cs"), """
            using System.Security.Cryptography;
            using Xunit;

            namespace Hello.Tests;

            public sealed class SealTests
            {
                [Fact]
                public void TagsAndSignaturesAreChecked()
                {
                    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
                    byte[] data = [1, 2, 3];
                    var signature = key.SignData(data, HashAlgorithmName.SHA384);
                    Assert.True(Seal.IsWhole([4, 5], data));
                    Assert.True(Seal.IsSigned(key.ExportSubjectPublicKeyInfoPem(), data, signature));
                    Assert.False(Seal.IsSigned(key.ExportSubjectPublicKeyInfoPem(), [1, 2], signature));
                }
            }
            """, token);

        foreach (var (solution, project) in new[] { ("Hello", "Hello"), ("Greetings", "Greetings"), ("Sample.Driver", "Sample.Driver"), ("Tally", "Tally") })
        {
            var directory = Path.Combine(work, solution);
            await Succeed("dotnet", ["build", project, "-c", "Release"], directory, environment);
            AssertSafe(Path.Combine(directory, project, "bin", "Release", "net11.0", project + ".dll"));
            await Succeed("dotnet", ["test", "--project", project + ".Tests"], directory, environment);
        }

        // A project cannot turn unsafe code back on: the SDK sets AllowUnsafeBlocks after the project body.
        var hello = Path.Combine(work, "Hello", "Hello");
        await File.WriteAllTextAsync(Path.Combine(hello, "Peek.cs"), "namespace Hello { public static class Peek { public static unsafe int At(int* p) => *p; } }", token);
        var csproj = Path.Combine(hello, "Hello.csproj");
        await File.WriteAllTextAsync(csproj, (await File.ReadAllTextAsync(csproj, token)).Replace("</DotKernelKind>", "</DotKernelKind><AllowUnsafeBlocks>true</AllowUnsafeBlocks>"), token);
        var unsafeBuild = await Run("dotnet", ["build", "Hello"], Path.Combine(work, "Hello"), environment);
        Assert.NotEqual(0, unsafeBuild.ExitCode);
        Assert.Contains("CS0227", unsafeBuild.StandardOutput);
        File.Delete(Path.Combine(hello, "Peek.cs"));

        await Succeed("dotnet", ["new", "tool-manifest"], work, environment);
        await Succeed("dotnet", ["tool", "install", "DotKernel.Dk", "--version", version, "--add-source", feed], work, environment);
        var print = await Succeed("dotnet", ["dk", "--root", RepositoryLayout.RepositoryRoot, "--print", "image", "--arch", "x64", "--app", "Hello/Hello"], work, environment);
        Assert.Equal($"DK_APPS=Hello={hello} build/build.sh --arch x64", print.StandardOutput.Trim());
        var refused = await Run("dotnet", ["dk", "--root", RepositoryLayout.RepositoryRoot, "run", "--arch", "mips"], work, environment);
        Assert.Equal(2, refused.ExitCode);
    }

    // A built app or library: safe (no UnverifiableCodeAttribute) and compiled against DotKernel's assemblies, not the BCL.
    private static void AssertSafe(string assembly)
    {
        using var stream = File.OpenRead(assembly);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var references = metadata.AssemblyReferences.Select(r => metadata.GetString(metadata.GetAssemblyReference(r).Name)).ToHashSet();
        Assert.Contains("DotKernel.Corlib", references);
        Assert.DoesNotContain("System.Runtime", references);
        Assert.DoesNotContain("System.Private.CoreLib", references);
        var attributes = metadata.GetCustomAttributes(EntityHandle.ModuleDefinition).Concat(metadata.GetCustomAttributes(EntityHandle.AssemblyDefinition));
        foreach (var handle in attributes)
        {
            var constructor = metadata.GetCustomAttribute(handle).Constructor;
            if (constructor.Kind != HandleKind.MemberReference)
                continue;
            var parent = metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent;
            if (parent.Kind == HandleKind.TypeReference)
                Assert.NotEqual("UnverifiableCodeAttribute", metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name));
        }
    }

    private static Task<ProcessResult> Run(string file, string[] arguments, string directory, Dictionary<string, string> environment) =>
        ExternalProcess.RunAsync(file, arguments, directory, StepTimeout, TestContext.Current.CancellationToken, environment);

    private static async Task<ProcessResult> Succeed(string file, string[] arguments, string directory, Dictionary<string, string> environment)
    {
        var result = await Run(file, arguments, directory, environment);
        Assert.True(result.ExitCode == 0, $"{file} {string.Join(" ", arguments)} failed.\n{result.Transcript}");
        return result;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_scratch, recursive: true);
        }
        catch (IOException)
        {
            // A scratch directory left behind is harmless; the next run makes its own.
        }
    }
}
