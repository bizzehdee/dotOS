using System.Collections.Immutable;
using DotKernel.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>
/// DK0002 to DK0005: the constructs the kernel's runtime does not support are reported, and their
/// supported neighbours are not.
/// </summary>
public sealed class KernelLanguageAnalyzerTests
{
    public static TheoryData<string, string> Rejected => new()
    {
        { "class C { [System.ThreadStatic] static int s_value; }", KernelLanguageAnalyzer.ThreadStaticId },
        { "class C { public virtual T Echo<T>(T value) => value; }", KernelLanguageAnalyzer.GenericVirtualMethodId },
        { "abstract class C { public abstract T Echo<T>(T value); }", KernelLanguageAnalyzer.GenericVirtualMethodId },
        { "interface I { T Echo<T>(T value); }", KernelLanguageAnalyzer.GenericVirtualMethodId },
        { "interface I { T Echo<T>(T value) => value; }", KernelLanguageAnalyzer.GenericVirtualMethodId },
        { "interface I<out T> { T Get(); }", KernelLanguageAnalyzer.VariantTypeParameterId },
        { "interface I<in T> { void Put(T value); }", KernelLanguageAnalyzer.VariantTypeParameterId },
        { "delegate T Make<out T>();", KernelLanguageAnalyzer.VariantTypeParameterId },
        { "class C { void M() { try { } catch { } } }", KernelLanguageAnalyzer.CatchClauseId },
        { "class C { void M() { try { } catch (System.Exception) { } finally { } } }", KernelLanguageAnalyzer.CatchClauseId },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void ReportsEachUnsupportedConstruct(string code, string id)
    {
        var diagnostic = Assert.Single(Analyze(code));
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void ReportsTheOverrideOfAGenericVirtualMethodToo()
    {
        var code = """
            class B { public virtual T Echo<T>(T value) => value; }
            class D : B { public override T Echo<T>(T value) => value; }
            """;
        Assert.Equal(2, Analyze(code).Count(d => d.Id == KernelLanguageAnalyzer.GenericVirtualMethodId));
    }

    [Theory]
    [InlineData("class C { static int s_value; }")]
    [InlineData("class C { public virtual int Area() => 1; }")]
    [InlineData("class C { public T Echo<T>(T value) => value; static T Pick<T>(T a) => a; }")]
    [InlineData("interface I { static abstract T Make<T>(); }")]
    [InlineData("interface I<T> { T Get(); }")]
    [InlineData("delegate T Make<T>();")]
    [InlineData("class C { int M() { try { return 1; } finally { } } }")]
    [InlineData("class C : System.IDisposable { public void Dispose() { } void M() { using (var c = new C()) { } } }")]
    public void AcceptsTheSupportedNeighbours(string code)
    {
        Assert.Empty(Analyze(code));
    }

    private static ImmutableArray<Diagnostic> Analyze(string code) => Snippets.Analyze(new KernelLanguageAnalyzer(), code);
}
