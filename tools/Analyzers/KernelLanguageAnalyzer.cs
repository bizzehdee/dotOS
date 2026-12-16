using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotKernel.Analyzers;

/// <summary>
/// The C# the kernel's runtime does not support, rejected at build time (plan M3 and §21, "Kernel language
/// subset"): DK0002 [ThreadStatic] fields, since thread-pointer registers belong to user mode; DK0003
/// generic virtual methods, which would need ILC's GVM tables and most of NativeAOT's type loader; DK0004
/// variant type parameters, since casts and dispatch are exact; DK0005 catch clauses, since `throw` is a
/// panic and a catch would never run.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KernelLanguageAnalyzer : DiagnosticAnalyzer
{
    public const string ThreadStaticId = "DK0002";
    public const string GenericVirtualMethodId = "DK0003";
    public const string VariantTypeParameterId = "DK0004";
    public const string CatchClauseId = "DK0005";

    private const string Category = "DotKernel.Runtime";

    private static readonly DiagnosticDescriptor ThreadStaticRule = new(
        ThreadStaticId,
        "Thread-static field in the kernel",
        "'{0}' is [ThreadStatic]; the kernel has no thread-local storage",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The thread pointer (FS, TPIDR_EL0, tp) belongs to user mode, and the link discards TLS sections; keep per-thread state in the thread object.");

    private static readonly DiagnosticDescriptor GenericVirtualMethodRule = new(
        GenericVirtualMethodId,
        "Generic virtual method in the kernel",
        "'{0}' is a generic virtual method, which the kernel's runtime cannot dispatch",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Dispatching a generic virtual method needs ILC's generic virtual method tables and most of NativeAOT's type loader; use a non-generic virtual method or a generic non-virtual one.");

    private static readonly DiagnosticDescriptor VariantTypeParameterRule = new(
        VariantTypeParameterId,
        "Variant type parameter in the kernel",
        "Type parameter '{0}' is {1}; the kernel's casts and interface dispatch do not support generic variance",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Casts and interface dispatch in the kernel are exact; a variant interface or delegate could be cast or called in ways they cannot resolve.");

    private static readonly DiagnosticDescriptor CatchClauseRule = new(
        CatchClauseId,
        "Catch clause in the kernel",
        "A catch clause never runs in the kernel: throw is a panic",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The kernel has no exception dispatch; report failures with return values (plan §20). try/finally is allowed.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [ThreadStaticRule, GenericVirtualMethodRule, VariantTypeParameterRule, CatchClauseRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        context.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
        context.RegisterSyntaxNodeAction(AnalyzeCatch, SyntaxKind.CatchClause);
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        foreach (var attribute in field.GetAttributes())
        {
            if (attribute.AttributeClass is { Name: "ThreadStaticAttribute" } type && type.ContainingNamespace?.ToDisplayString() == "System")
            {
                context.ReportDiagnostic(Diagnostic.Create(ThreadStaticRule, field.Locations[0], field.Name));
                return;
            }
        }
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (!method.IsGenericMethod || method.IsStatic)
            return;

        var dispatched = method.IsVirtual || method.IsAbstract || method.IsOverride
            || method.ContainingType?.TypeKind == TypeKind.Interface;
        if (dispatched)
            context.ReportDiagnostic(Diagnostic.Create(GenericVirtualMethodRule, method.Locations[0], method.Name));
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        foreach (var parameter in type.TypeParameters)
        {
            if (parameter.Variance == VarianceKind.None)
                continue;
            var kind = parameter.Variance == VarianceKind.Out ? "covariant (out)" : "contravariant (in)";
            context.ReportDiagnostic(Diagnostic.Create(VariantTypeParameterRule, parameter.Locations[0], parameter.Name, kind));
        }
    }

    private static void AnalyzeCatch(SyntaxNodeAnalysisContext context)
        => context.ReportDiagnostic(Diagnostic.Create(CatchClauseRule, ((CatchClauseSyntax)context.Node).CatchKeyword.GetLocation()));
}
