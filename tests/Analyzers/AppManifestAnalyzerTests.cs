using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>DK3001 to DK3010 (#201): what an app's project says is checked as the system would check it.</summary>
public sealed class AppManifestAnalyzerTests
{
    [Theory]
    [InlineData("DK3001", "DotOSServices", "services = time, clock", "an unknown service 'clock'")]
    [InlineData("DK3001", "DotOSServices", "services = time, time", "the service 'time' appears twice")]
    [InlineData("DK3001", "DotOSServices", "services = time; console", "';' begins a comment")]
    [InlineData("DK3001", "DotOSServices", "services = time # the clock", "'#' begins a comment")]
    [InlineData("DK3002", "DotOSNetwork", "network = world", "an unknown network 'world'")]
    [InlineData("DK3003", "DotOSListen", "network = local\nlisten = 8080", "a bad port '8080'")]
    [InlineData("DK3003", "DotOSListen", "listen = tcp/8080", "'listen' needs 'network' to say to whom")]
    [InlineData("DK3004", "DotOSData", "data = read", "an unknown use of data 'read'")]
    [InlineData("DK3005", "DotOSMemoryMiB", "memory_mib = lots", "a bad memory_mib value")]
    [InlineData("DK3005", "DotOSMemoryMiB", "memory_mib = 65", "over the 64 MiB an app may have")]
    [InlineData("DK3006", "DotOSThreads", "threads = 0", "a bad threads value")]
    [InlineData("DK3006", "DotOSThreads", "threads = 33", "over the 32 an app may have")]
    [InlineData("DK3007", "DotOSCapabilities", "capabilities = -1", "a bad capabilities value")]
    [InlineData("DK3007", "DotOSCapabilities", "capabilities = 257", "over the 256 an app may have")]
    [InlineData("DK3008", "DotOSRestart", "restart = always", "a bad restart value 'always'")]
    [InlineData("DK3009", "DotOSSettings", "config.count = int three", "the default 'three' of count is not a int")]
    [InlineData("DK3009", "DotOSSettings", "config.a = int 1\nconfig.a = int 2", "'a' is declared twice")]
    [InlineData("DK3009", "DotOSSettings", "greeting = string hello", "an unknown key 'greeting'")]
    [InlineData("DK3009", "DotOSSettings", "config.greeting", "is not 'config.<key> = <type> <default>'")]
    public void AWrongValueIsReportedAtItsProperty(string id, string property, string manifest, string problem)
    {
        var diagnostic = Assert.Single(Analyze(manifest, Project(property)));
        Assert.Equal((id, DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.StartsWith(property + ": ", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains(problem, diagnostic.GetMessage(), StringComparison.Ordinal);
        var line = diagnostic.Location.GetLineSpan();
        Assert.Equal(("/work/App.csproj", new LinePosition(3, 5)), (line.Path, line.StartLinePosition));
    }

    [Fact]
    public void AManifestThatIsTooLongIsReported()
    {
        var settings = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"config.k{i} = string {new string('x', 80)}"));
        Assert.Equal("DK3009", Assert.Single(Analyze(settings, Project("DotOSSettings"))).Id);
    }

    [Fact]
    public void EachWrongValueIsReported() =>
        Assert.Equal(["DK3001", "DK3005", "DK3009"], Analyze("services = clock\nmemory_mib = 0\nconfig.a = float 1", Project("DotOSServices")).Select(each => each.Id).Order());

    [Theory]
    [InlineData("")]
    [InlineData("services = time, console, gui\nmemory_mib = 64\nthreads = 32\ncapabilities = 256\nrestart = on-crash\nnetwork = machine, local\nlisten = tcp/80, udp/53\ndata = write, shared-read\nconfig.greeting = string hello; #1\n")]
    public void WhatIsRightIsNot(string manifest) => Assert.Empty(Analyze(manifest, Project("DotOSServices")));

    [Theory]
    [InlineData("DotOSService")]
    [InlineData("DotOSMemoryMB")]
    [InlineData("dotosSettings2")]
    public void AMisspeltNameIsReportedWhereItStands(string name)
    {
        var diagnostic = Assert.Single(Analyze(null, Project(name)));
        Assert.Equal("DK3010", diagnostic.Id);
        Assert.Contains($"'{name}'", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(new LinePositionSpan(new(3, 5), new(3, 5 + name.Length)), diagnostic.Location.GetLineSpan().Span);
    }

    [Fact]
    public void OtherPropertiesAndElementsAreLeftAlone()
    {
        Assert.Empty(Analyze(null, Project("DotOSKind")));
        Assert.Empty(Analyze(null, Project("MyOwn")));
        Assert.Empty(Analyze(null, "<Project><ItemGroup><DotOSThing /></ItemGroup></Project>"));
        Assert.Empty(Analyze(null, "<Project><PropertyGroup>"));
    }

    private static string Project(string property) => $"<Project Sdk=\"DotOS.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <{property}>value</{property}>\n  </PropertyGroup>\n</Project>\n";

    private static ImmutableArray<Diagnostic> Analyze(string? manifest, string project)
    {
        var files = ImmutableArray.Create<AdditionalText>(new Text("/work/App.csproj", project));
        if (manifest != null)
            files = files.Add(new Text("/work/bin/app.manifest", manifest));
        var compilation = CSharpCompilation.Create("App", [], [], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        return compilation.WithAnalyzers([new AppManifestAnalyzer()], new AnalyzerOptions(files))
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }

    private sealed class Text(string path, string text) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }
}
