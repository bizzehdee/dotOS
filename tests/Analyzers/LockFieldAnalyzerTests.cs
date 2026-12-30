using DotOS.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>DK0008: a readonly field makes a lock useless (#220).</summary>
public sealed class LockFieldAnalyzerTests
{
    private const string Locks = "namespace DotOS.User.Runtime { public struct Lock { int _s; public void Enter() => _s = 1; } } namespace DotKernel.Core.Sync { struct SpinLock { int _s; } } namespace Other { struct Lock { } } ";

    [Theory]
    [InlineData("class C { readonly DotOS.User.Runtime.Lock _lock = new(); }")]
    [InlineData("class C { static readonly DotOS.User.Runtime.Lock s_lock; }")]
    [InlineData("class C { private readonly DotKernel.Core.Sync.SpinLock _lock; }")]
    public void ReportsAReadOnlyLock(string code)
    {
        var diagnostic = Assert.Single(Snippets.Analyze(new LockFieldAnalyzer(), Locks + code));
        Assert.Equal((LockFieldAnalyzer.ReadOnlyLockId, DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
    }

    [Theory]
    [InlineData("class C { DotOS.User.Runtime.Lock _lock; }")]
    [InlineData("class C { static DotKernel.Core.Sync.SpinLock s_lock; }")]
    [InlineData("class C { readonly Other.Lock _lock; }")]
    [InlineData("class C { readonly System.Threading.Lock _lock = new(); }")]
    public void AcceptsTheOthers(string code) => Assert.Empty(Snippets.Analyze(new LockFieldAnalyzer(), Locks + code));
}
