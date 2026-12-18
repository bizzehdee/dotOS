using System.Collections.Immutable;
using DotKernel.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>DK0007 (#45): each kind of unsafe code is reported, and the safe neighbours of each are not.</summary>
public sealed class SafeCodeAnalyzerTests
{
    public static TheoryData<string> Rejected =>
    [
        "class C { unsafe void M() { } }",
        "unsafe class C { }",
        "unsafe struct S { }",
        "class C { void M() { unsafe { } } }",
        "class C { unsafe void M(int* p) { } }",
        "class C { unsafe delegate*<void> F; }",
        "class C { unsafe void M(int[] a) { fixed (int* p = a) { } } }",
        "class C { void M(object o) { System.Runtime.CompilerServices.Unsafe.As<string>(o); } }",
        "class C { int M() => System.Runtime.CompilerServices.Unsafe.SizeOf<int>(); }",
        "class C { void M() { unsafe void Local() { } } }",
    ];

    [Theory]
    [MemberData(nameof(Rejected))]
    public void ReportsUnsafeCode(string code)
    {
        var diagnostics = Analyze(code);
        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal(SafeCodeAnalyzer.Id, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Theory]
    [InlineData("class C { void M() { System.Span<byte> s = stackalloc byte[16]; s[0] = 1; } }")]
    [InlineData("class C { int M(int[] a) => a.Length; }")]
    [InlineData("class C { string M(object o) => o as string; }")]
    [InlineData("struct S { public int X; }")]
    [InlineData("class C { void M(System.Action a) => a(); }")]
    public void AcceptsSafeCode(string code) => Assert.Empty(Analyze(code));

    private static ImmutableArray<Diagnostic> Analyze(string code) => Snippets.Analyze(new SafeCodeAnalyzer(), code);
}
