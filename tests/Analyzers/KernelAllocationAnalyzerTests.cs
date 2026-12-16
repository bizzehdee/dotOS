using System.Collections.Immutable;
using DotKernel.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// DK0001 on each kind of allocating expression, outside and inside [KernelAllocates], and its silence on
/// code that does not allocate. Snippets are compiled against the test's own runtime.
/// </summary>
public sealed class KernelAllocationAnalyzerTests
{
    private const string Attribute = """
        namespace DotKernel.Core
        {
            [System.AttributeUsage(System.AttributeTargets.Method | System.AttributeTargets.Constructor | System.AttributeTargets.Class | System.AttributeTargets.Struct | System.AttributeTargets.Property)]
            internal sealed class KernelAllocatesAttribute : System.Attribute { }
        }
        """;

    public static TheoryData<string, string> Allocations => new()
    {
        { "object o = new object();", "new Object" },
        { "var a = new int[3];", "An array creation" },
        { "object o = 5;", "Boxing Int32" },
        { "System.Action a = () => { };", "A delegate creation" },
        { "System.Action a = M;", "A delegate creation" },
        { "int x = 1; string s = $\"{x}\";", "String interpolation" },
        { "string a = M2(); string b = a + \"y\";", "String concatenation" },
        { "int[] a = [1, 2];", "A collection expression" },
        { "var o = new { A = 1 };", "An anonymous object" },
        { "P(1, 2);", "A params array" },
    };

    [Theory]
    [MemberData(nameof(Allocations))]
    public void ReportsEachAllocationOutsideAnApprovedSite(string statement, string expected)
    {
        var diagnostics = Analyze(Wrap(statement, approved: false));

        Assert.Contains(diagnostics, d => d.Id == KernelAllocationAnalyzer.DiagnosticId && d.GetMessage().StartsWith(expected, StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Allocations))]
    public void AcceptsEachAllocationInsideAnApprovedMethod(string statement, string expected)
    {
        _ = expected;
        Assert.Empty(Analyze(Wrap(statement, approved: true)));
    }

    [Fact]
    public void ReportsNewOfATypeParameterThatMayBeAClass()
    {
        var code = """
            class C
            {
                static T Any<T>() where T : new() => new T();
                static T Value<T>() where T : struct => new T();
            }
            """;
        var diagnostic = Assert.Single(Analyze(code));
        Assert.StartsWith("new T()", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var s = new S();")]
    [InlineData("System.Span<int> s = stackalloc int[4];")]
    [InlineData("const string a = \"x\"; string b = a + \"y\";")]
    [InlineData("delegate*<void> f = &Static;")]
    [InlineData("int x = 2 + 3;")]
    [InlineData("string s = \"literal\";")]
    public void IgnoresWhatDoesNotAllocate(string statement)
    {
        var code = $$"""
            unsafe class C
            {
                struct S { public int X; }
                static void Static() { }
                void M() { {{statement}} }
            }
            """;
        Assert.Empty(Analyze(code));
    }

    [Fact]
    public void AnApprovedTypeCoversItsMembersAndNestedFunctions()
    {
        var code = """
            [DotKernel.Core.KernelAllocates]
            class C
            {
                object Field = new object();
                object Property => new object();
                void M()
                {
                    Local();
                    void Local() { var a = new int[1]; }
                }
            }
            """;
        Assert.Empty(Analyze(code));
    }

    [Fact]
    public void AnApprovedPropertyCoversItsAccessorsOnly()
    {
        var code = """
            class C
            {
                [DotKernel.Core.KernelAllocates]
                object Approved => new object();
                object NotApproved => new object();
            }
            """;
        var diagnostics = Analyze(code);
        Assert.Single(diagnostics);
    }

    [Fact]
    public void AttributesAreNotAllocations()
    {
        var code = """
            class C
            {
                [System.Obsolete("not an allocation")]
                void M() { }
            }
            """;
        Assert.Empty(Analyze(code));
    }

    private static string Wrap(string statement, bool approved) => $$"""
        class C
        {
            {{(approved ? "[DotKernel.Core.KernelAllocates]" : "")}}
            void M() { {{statement}} }
            static string M2() => "x";
            static void P(params int[] values) { }
        }
        """;

    private static ImmutableArray<Diagnostic> Analyze(string code)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = new[] { CSharpSyntaxTree.ParseText(code, parse), CSharpSyntaxTree.ParseText(Attribute, parse) };
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("Snippet", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "the snippet does not compile:\n" + string.Join("\n", errors));

        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new KernelAllocationAnalyzer());
        return compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }
}
