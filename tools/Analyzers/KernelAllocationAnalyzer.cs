using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotKernel.Analyzers;

/// <summary>
/// DK0001: an expression that allocates on the kernel heap, outside a method, constructor or type marked
/// [KernelAllocates] (plan §21, "Kernel allocation sites"). The kernel has no GC: every allocation must be
/// freed by hand, so every allocation site is marked and reviewed. Reported: <c>new</c> of a class
/// (including <c>new T()</c> and anonymous objects), array creation (including implicit params arrays),
/// boxing, delegate creation (lambdas and method groups included), non-constant string concatenation and
/// interpolation, and collection expressions.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class KernelAllocationAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "DK0001";

    private const string AttributeNamespace = "DotKernel.Core";
    private const string AttributeName = "KernelAllocatesAttribute";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId,
        "Kernel allocation outside an approved site",
        "{0} allocates on the kernel heap; mark the method or type [KernelAllocates] if it must allocate",
        "DotKernel.Memory",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The kernel has no GC, so every allocation needs a matching Kernel.Free. Allocation sites must be marked [KernelAllocates] so that they are visible and reviewed.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterOperationAction(
            Analyze,
            OperationKind.ObjectCreation,
            OperationKind.TypeParameterObjectCreation,
            OperationKind.AnonymousObjectCreation,
            OperationKind.ArrayCreation,
            OperationKind.Conversion,
            OperationKind.DelegateCreation,
            OperationKind.InterpolatedString,
            OperationKind.Binary,
            OperationKind.CollectionExpression);
    }

    private static void Analyze(OperationAnalysisContext context)
    {
        var what = Describe(context.Operation);
        if (what is null || InAttribute(context.Operation) || IsApproved(context.Operation, context.ContainingSymbol))
            return;
        context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), what));
    }

    private static string? Describe(IOperation operation) => operation switch
    {
        IObjectCreationOperation creation when creation.Type is { IsReferenceType: true } type => $"new {type.Name}",
        ITypeParameterObjectCreationOperation creation when creation.Type is not { IsValueType: true } => "new T()",
        IAnonymousObjectCreationOperation => "An anonymous object",
        IArrayCreationOperation creation => creation.IsImplicit ? "A params array" : "An array creation",
        IConversionOperation conversion when conversion.GetConversion().IsBoxing => $"Boxing {conversion.Operand.Type?.Name ?? "a value"}",
        IDelegateCreationOperation => "A delegate creation",
        IInterpolatedStringOperation interpolation when !interpolation.ConstantValue.HasValue => "String interpolation",
        IBinaryOperation { OperatorKind: BinaryOperatorKind.Add, Type.SpecialType: SpecialType.System_String } binary
            when !binary.ConstantValue.HasValue => "String concatenation",
        ICollectionExpressionOperation => "A collection expression",
        _ => null,
    };

    // Attributes are metadata: Roslyn shows their arguments as object creations, but nothing runs.
    private static bool InAttribute(IOperation operation)
    {
        for (var current = operation; current is not null; current = current.Parent)
        {
            if (current is IAttributeOperation)
                return true;
        }

        return false;
    }

    // Approved when the innermost enclosing symbol (a local function or lambda included), a member around
    // it, or any type containing it carries [KernelAllocates].
    private static bool IsApproved(IOperation operation, ISymbol containingSymbol)
    {
        var symbol = operation.SemanticModel?.GetEnclosingSymbol(operation.Syntax.SpanStart) ?? containingSymbol;
        for (var current = symbol; current is not null; current = current.ContainingSymbol)
        {
            if (current is INamespaceSymbol)
                return false;
            if (HasAttribute(current))
                return true;
            if (current is IMethodSymbol { AssociatedSymbol: { } property } && HasAttribute(property))
                return true;
        }

        return false;
    }

    private static bool HasAttribute(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            var type = attribute.AttributeClass;
            if (type is { Name: AttributeName } && type.ContainingNamespace?.ToDisplayString() == AttributeNamespace)
                return true;
        }

        return false;
    }
}
