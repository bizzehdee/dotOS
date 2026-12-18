using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotKernel.Analyzers;

/// <summary>
/// DK0007 (#45, plan P2): unsafe code in a project that must be safe C#: an <c>unsafe</c> member, type or block, a
/// pointer or function-pointer type, a <c>fixed</c> statement, or a use of <c>System.Runtime.CompilerServices.Unsafe</c>
/// or of the runtime's <c>Internal.Runtime</c> types. The compiler already refuses most of these with unsafe disabled, and
/// the safe corlib surface hides the rest; this is the double check the plan asks for. It is turned on only for safe
/// project kinds (src/Analyzers/safe.globalconfig).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SafeCodeAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "DK0007";

    private static readonly DiagnosticDescriptor Rule = new(
        Id,
        "Unsafe code in a safe project",
        "{0} is unsafe code; apps, drivers, subsystems and libraries are safe C# only",
        "DotKernel.Safety",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Only the trusted core (kernel, corlib, user runtime) may use unsafe code (plan P2); move it there behind a safe API.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(
            AnalyzeSyntax,
            SyntaxKind.UnsafeStatement,
            SyntaxKind.PointerType,
            SyntaxKind.FunctionPointerType,
            SyntaxKind.FixedStatement,
            SyntaxKind.MethodDeclaration,
            SyntaxKind.ConstructorDeclaration,
            SyntaxKind.PropertyDeclaration,
            SyntaxKind.FieldDeclaration,
            SyntaxKind.ClassDeclaration,
            SyntaxKind.StructDeclaration,
            SyntaxKind.LocalFunctionStatement,
            SyntaxKind.OperatorDeclaration,
            SyntaxKind.IndexerDeclaration);
        context.RegisterOperationAction(
            AnalyzeUse,
            OperationKind.Invocation,
            OperationKind.MethodReference,
            OperationKind.FieldReference,
            OperationKind.PropertyReference);
    }

    private static void AnalyzeSyntax(SyntaxNodeAnalysisContext context)
    {
        switch (context.Node)
        {
            case UnsafeStatementSyntax node:
                context.ReportDiagnostic(Diagnostic.Create(Rule, node.UnsafeKeyword.GetLocation(), "An unsafe block"));
                return;
            case PointerTypeSyntax node:
                context.ReportDiagnostic(Diagnostic.Create(Rule, node.GetLocation(), $"The pointer type '{node}'"));
                return;
            case FunctionPointerTypeSyntax node:
                context.ReportDiagnostic(Diagnostic.Create(Rule, node.GetLocation(), "A function pointer type"));
                return;
            case FixedStatementSyntax node:
                context.ReportDiagnostic(Diagnostic.Create(Rule, node.FixedKeyword.GetLocation(), "A fixed statement"));
                return;
        }

        var modifiers = context.Node switch
        {
            MemberDeclarationSyntax member => member.Modifiers,
            LocalFunctionStatementSyntax local => local.Modifiers,
            _ => default,
        };
        foreach (var modifier in modifiers)
        {
            if (modifier.IsKind(SyntaxKind.UnsafeKeyword))
                context.ReportDiagnostic(Diagnostic.Create(Rule, modifier.GetLocation(), "An unsafe declaration"));
        }
    }

    private static void AnalyzeUse(OperationAnalysisContext context)
    {
        var symbol = context.Operation switch
        {
            IInvocationOperation invocation => (ISymbol)invocation.TargetMethod,
            IMethodReferenceOperation method => method.Method,
            IFieldReferenceOperation field => field.Field,
            IPropertyReferenceOperation property => property.Property,
            _ => null,
        };
        var type = symbol?.ContainingType;
        if (type == null)
            return;
        var name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
        if (name == "System.Runtime.CompilerServices.Unsafe" || name.StartsWith("Internal.Runtime.", StringComparison.Ordinal))
            context.ReportDiagnostic(Diagnostic.Create(Rule, context.Operation.Syntax.GetLocation(), $"'{name}.{symbol!.Name}'"));
    }
}
