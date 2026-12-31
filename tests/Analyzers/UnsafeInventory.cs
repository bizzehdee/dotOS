using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotOS.Tests.Analyzers;

/// <summary>
/// The unsafe inventory (#45, plan P2): every member of the trusted core (the kernel, the corlib, the user runtime and the
/// shared ABI) that contains unsafe code, one sorted line each, with what makes it unsafe and how often. Read from syntax
/// alone; no line numbers, so edits elsewhere in a file leave it unchanged.
/// </summary>
internal static class UnsafeInventory
{
    public static readonly string[] Roots = ["src/Kernel", "src/Boot", "src/Corlib", "src/User/Runtime", "src/Abi"];

    public static string Generate(string repositoryRoot)
    {
        var lines = new List<string>();
        foreach (var root in Roots)
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(repositoryRoot, root), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(repositoryRoot, file).Replace('\\', '/');
                if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
                    continue;
                var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: []));
                foreach (var member in tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>())
                {
                    if (member is BaseNamespaceDeclarationSyntax)
                        continue;
                    var line = Describe(member);
                    if (line != null)
                        lines.Add($"{relative} | {Name(member)} | {line}");
                }
            }
        }

        lines.Sort(StringComparer.Ordinal);
        var text = new StringBuilder();
        text.Append("# The trusted core's unsafe code (#45, plan P2): regenerate with DK_UPDATE_UNSAFE_INVENTORY=1 dotnet test --project tests/Analyzers,\n");
        text.Append("# and review every changed line. One line per member: file | member | what is unsafe in it.\n");
        foreach (var line in lines)
            text.Append(line).Append('\n');
        return text.ToString();
    }

    // What is unsafe in this member itself; a type's own line counts only its modifier, since its members have their own.
    private static string? Describe(MemberDeclarationSyntax member)
    {
        var parts = new List<string>();
        if (member.Modifiers.Any(SyntaxKind.UnsafeKeyword))
            parts.Add("unsafe");
        if (member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)
            return parts.Count == 0 ? null : string.Join(", ", parts);

        var nodes = member.DescendantNodesAndSelf().ToList();
        Count(parts, "unsafe blocks", nodes.OfType<UnsafeStatementSyntax>().Count());
        Count(parts, "fixed", nodes.OfType<FixedStatementSyntax>().Count());
        Count(parts, "pointer types", nodes.OfType<PointerTypeSyntax>().Count());
        Count(parts, "function pointers", nodes.OfType<FunctionPointerTypeSyntax>().Count());
        Count(parts, "address-of", nodes.OfType<PrefixUnaryExpressionSyntax>().Count(n => n.IsKind(SyntaxKind.AddressOfExpression)));
        Count(parts, "Unsafe calls", nodes.OfType<MemberAccessExpressionSyntax>().Count(n => n.Expression.ToString() is "Unsafe" or "System.Runtime.CompilerServices.Unsafe"));
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static void Count(List<string> parts, string what, int count)
    {
        if (count > 0)
            parts.Add($"{what} {count}");
    }

    // Namespace.Type.Member, with a method's parameter types so overloads stay apart.
    private static string Name(MemberDeclarationSyntax member)
    {
        var path = new List<string>();
        for (SyntaxNode? node = member.Parent; node != null; node = node.Parent)
        {
            switch (node)
            {
                case BaseTypeDeclarationSyntax type:
                    path.Insert(0, type.Identifier.Text);
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    path.Insert(0, ns.Name.ToString());
                    break;
            }
        }

        path.Add(member switch
        {
            BaseTypeDeclarationSyntax type => type.Identifier.Text,
            DelegateDeclarationSyntax d => d.Identifier.Text,
            MethodDeclarationSyntax m => $"{m.Identifier.Text}({Parameters(m.ParameterList)})",
            ConstructorDeclarationSyntax c => $".ctor({Parameters(c.ParameterList)})",
            DestructorDeclarationSyntax => "Finalize()",
            OperatorDeclarationSyntax o => $"operator {o.OperatorToken.Text}({Parameters(o.ParameterList)})",
            ConversionOperatorDeclarationSyntax c => $"operator {c.Type}({Parameters(c.ParameterList)})",
            IndexerDeclarationSyntax i => $"this[{string.Join(", ", i.ParameterList.Parameters.Select(p => p.Type?.ToString()))}]",
            PropertyDeclarationSyntax p => p.Identifier.Text,
            EventDeclarationSyntax e => e.Identifier.Text,
            BaseFieldDeclarationSyntax f => string.Join(", ", f.Declaration.Variables.Select(v => v.Identifier.Text)),
            _ => member.Kind().ToString(),
        });
        return string.Join(".", path);
    }

    private static string Parameters(ParameterListSyntax list) => string.Join(", ", list.Parameters.Select(p => p.Type?.ToString()));
}
