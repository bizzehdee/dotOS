using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotKernel.Analyzers;

/// <summary>
/// DK0006: a volatile read is not an acquire on riscv64, where .NET 11's JIT fences before the load and
/// not after it (docs/toolchain.md, "Atomics and locks"). Kernel code reads with <c>HalCpu.LoadAcquire</c>
/// instead, so this rejects <c>Volatile.Read</c> outside the HAL, which implements LoadAcquire per
/// architecture, and <c>volatile</c> fields anywhere, since every read of one is a volatile read.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KernelOrderingAnalyzer : DiagnosticAnalyzer
{
    public const string VolatileReadId = "DK0006";

    private const string Category = "DotKernel.Ordering";
    private const string HalNamespace = "DotKernel.Hal";

    private static readonly DiagnosticDescriptor VolatileReadRule = new(
        VolatileReadId,
        "Volatile read in the kernel",
        "{0} is not an acquire on riscv64; use HalCpu.LoadAcquire",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "On riscv64 the JIT compiles a volatile load as `fence rw,rw` followed by the load, so later accesses can be performed before it. HalCpu.LoadAcquire adds the missing barrier; Volatile.Write is a correct release everywhere.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [VolatileReadRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
        context.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (field.IsVolatile)
            context.ReportDiagnostic(Diagnostic.Create(VolatileReadRule, field.Locations[0], $"Reading volatile field '{field.Name}'"));
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        if (method.Name != "Read" || method.ContainingType?.ToDisplayString() != "System.Threading.Volatile")
            return;
        if (IsInHal(context.ContainingSymbol.ContainingNamespace))
            return;

        context.ReportDiagnostic(Diagnostic.Create(VolatileReadRule, context.Operation.Syntax.GetLocation(), "Volatile.Read"));
    }

    private static bool IsInHal(INamespaceSymbol? ns)
    {
        var name = ns?.ToDisplayString() ?? "";
        return name == HalNamespace || name.StartsWith(HalNamespace + ".", System.StringComparison.Ordinal);
    }
}
