using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotOS.Analyzers;

/// <summary>DK0008: a lock that is a struct does nothing in a <c>readonly</c> field, because C# enters a copy of it (#220).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LockFieldAnalyzer : DiagnosticAnalyzer
{
    public const string ReadOnlyLockId = "DK0008";

    private const string UserLock = "DotOS.User.Runtime.Lock";
    private const string KernelLock = "DotKernel.Core.Sync.SpinLock";

    private static readonly DiagnosticDescriptor ReadOnlyLockRule = new(
        ReadOnlyLockId,
        "Lock in a readonly field",
        "'{0}' is readonly, so Enter and Exit work on a copy and lock nothing; remove readonly",
        "DotOS.Safety",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Lock and SpinLock are structs whose methods change them. On a readonly field C# calls such a method on a copy.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [ReadOnlyLockRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (field.IsReadOnly && field.Type.IsValueType && field.Type.ToDisplayString() is UserLock or KernelLock)
            context.ReportDiagnostic(Diagnostic.Create(ReadOnlyLockRule, field.Locations[0], field.Name));
    }
}
