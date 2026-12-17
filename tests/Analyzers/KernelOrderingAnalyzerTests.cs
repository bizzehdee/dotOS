using System.Collections.Immutable;
using DotKernel.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DotKernel.Tests.Analyzers;

/// <summary>DK0006: volatile reads, which are not acquires on riscv64, are reported outside the HAL.</summary>
public sealed class KernelOrderingAnalyzerTests
{
    [Theory]
    [InlineData("namespace DotKernel.Core { class C { static int s_v; static int M() => System.Threading.Volatile.Read(ref s_v); } }")]
    [InlineData("class C { static long s_v; static long M() => System.Threading.Volatile.Read(ref s_v); }")]
    [InlineData("namespace DotKernel.Halo { class C { static int s_v; static int M() => System.Threading.Volatile.Read(ref s_v); } }")]
    [InlineData("namespace DotKernel.Core { class C { static volatile int s_flag; } }")]
    [InlineData("namespace DotKernel.Hal.X64 { class C { volatile bool _ready; } }")]
    public void ReportsVolatileReadsOutsideTheHal(string code)
    {
        var diagnostic = Assert.Single(Analyze(code));
        Assert.Equal(KernelOrderingAnalyzer.VolatileReadId, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData("namespace DotKernel.Hal { class C { static int s_v; static int M() => System.Threading.Volatile.Read(ref s_v); } }")]
    [InlineData("namespace DotKernel.Hal.RiscV64 { class C { static int s_v; static int M() => System.Threading.Volatile.Read(ref s_v); } }")]
    [InlineData("namespace DotKernel.Core { class C { static int s_v; static void M() => System.Threading.Volatile.Write(ref s_v, 1); } }")]
    [InlineData("namespace DotKernel.Core { class C { static int s_v; static int M() => System.Threading.Interlocked.CompareExchange(ref s_v, 1, 0); } }")]
    [InlineData("namespace DotKernel.Core { class Volatile { public static int Read(ref int v) => v; } class C { static int s_v; static int M() => Volatile.Read(ref s_v); } }")]
    public void AcceptsTheHalWritesAndOtherAtomics(string code)
    {
        Assert.Empty(Analyze(code));
    }

    private static ImmutableArray<Diagnostic> Analyze(string code) => Snippets.Analyze(new KernelOrderingAnalyzer(), code);
}
