using System.Collections.Immutable;
using DotKernel.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// DK2001-DK2004 (#50): a driver's attributes are checked at compile time with the manifest's own rules, so a driver that
/// compiles gets a manifest dk-manifest writes and the Device subsystem accepts.
/// </summary>
public sealed class DriverAttributeAnalyzerTests
{
    private const string Good = """
        using DotKernel.Drivers;
        [Driver("virtio-blk", Version = "1.2.0")]
        [MatchPci(0x1AF4, 0x1042)]
        [MatchDeviceTree("virtio,mmio")]
        [MatchAcpi("PNP0303")]
        sealed class D { }
        """;

    [Fact]
    public void AWellFormedDriverIsQuiet() => Assert.Empty(Analyze("Driver", Good));

    [Theory]
    [InlineData("[Driver(\"Virtio\")] sealed class D { }")]
    [InlineData("[Driver(\"-x\")] sealed class D { }")]
    [InlineData("[Driver(\"x\", Version = \"1.2\")] sealed class D { }")]
    [InlineData("[Driver(\"x\", Version = \"01.2.3\")] sealed class D { }")]
    public void ABadNameOrVersionIsDk2001(string code) =>
        Assert.Equal("DK2001", Assert.Single(Analyze("Driver", "using DotKernel.Drivers; " + code)).Id);

    [Theory]
    [InlineData("[MatchAcpi(\"pnp0303\")]")]
    [InlineData("[MatchAcpi(\"PNP03\")]")]
    [InlineData("[MatchDeviceTree(\"Arm,PL011\")]")]
    [InlineData("[MatchDeviceTree(\"\")]")]
    [InlineData("[MatchFileSystem(\"FAT32\")]")]
    [InlineData("[MatchVolumeType(\"0C\")]")]
    public void AMalformedMatchIsDk2002(string match) =>
        Assert.Equal("DK2002", Assert.Single(Analyze("Driver", "using DotKernel.Drivers; [Driver(\"x\")] " + match + " sealed class D { }")).Id);

    [Fact]
    public void ASecondDriverClassIsDk2003()
    {
        var diagnostics = Analyze("Driver", "using DotKernel.Drivers; [Driver(\"a\")] sealed class A { } [Driver(\"b\")] sealed class B { }");
        Assert.Equal("DK2003", Assert.Single(diagnostics).Id);
    }

    [Theory]
    [InlineData("App")]
    [InlineData("Subsystem")]
    [InlineData("")]
    public void ADriverOutsideADriverProjectIsDk2004(string kind) =>
        Assert.Equal("DK2004", Assert.Single(Analyze(kind, Good)).Id);

    // The driver attributes come from the library's own source, as a driver project compiles against them.
    private static ImmutableArray<Diagnostic> Analyze(string kind, string code)
    {
        var root = RepositoryRoot();
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = new[] { code, File.ReadAllText(Path.Combine(root, "src/User/Sdk.Drivers/DriverAttributes.cs")) }
            .Select(source => CSharpSyntaxTree.ParseText(source, parse));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Driver", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "the snippet does not compile:\n" + string.Join("\n", errors));
        var options = new AnalyzerOptions([], new KindOptions(kind));
        return compilation.WithAnalyzers([new DriverAttributeAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }

    internal static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Kernel")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("the repository root was not found above the test's directory");
    }

    // build_property.DotKernelKind, as MSBuild passes it through CompilerVisibleProperty.
    private sealed class KindOptions(string kind) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(kind);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(null);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options(null);

        private sealed class Options(string? kind) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, out string value)
            {
                value = kind ?? string.Empty;
                return kind != null && kind.Length > 0 && key == "build_property.DotKernelKind";
            }
        }
    }
}
