using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotKernel.IpcGenerator;

/// <summary>
/// Writes an IPC client proxy and a server dispatcher for every interface marked <c>[IpcInterface]</c> (#46, plan §8), in
/// the wire format <c>DotKernel.Ipc.IpcWire</c> defines. Methods return <c>Status</c> and take integers, <c>bool</c>,
/// <c>char</c>, enums, <c>string</c>, <c>byte[]</c>, <c>ReadOnlySpan&lt;byte&gt;</c> (in only) and capability handles
/// (<c>Endpoint</c>, <c>Notification</c>, <c>MemoryObject</c>, or any capability as <c>Capability</c>, #56), or <c>out</c>
/// parameters of those types. The generated
/// code is safe C#, using only the runtime's public IPC API.
/// </summary>
[Generator]
public sealed class IpcGenerator : IIncrementalGenerator
{
    public const string AttributeName = "DotKernel.Ipc.IpcInterfaceAttribute";
    private const string MethodAttributeName = "DotKernel.Ipc.IpcMethodAttribute";
    private const string Status = "global::DotKernel.Abi.Status";
    private const int MaxWords = 132;
    private const int MaxCapabilities = 4;

    public static readonly DiagnosticDescriptor UnsupportedType = new(
        "DK1001", "IPC cannot carry this type",
        "'{0}' has type '{1}', which IPC cannot carry: use integers, bool, char, enums, string, byte[], ReadOnlySpan<byte> (in only) or Endpoint, Notification, MemoryObject or Capability",
        "DotKernel.Ipc", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor NotStatus = new(
        "DK1002", "An IPC method returns Status",
        "'{0}' returns '{1}'; an IPC method returns DotKernel.Abi.Status, with results as out parameters",
        "DotKernel.Ipc", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor BadId = new(
        "DK1003", "Every IPC method has its own id",
        "'{0}' {1}",
        "DotKernel.Ipc", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TooLarge = new(
        "DK1004", "An IPC method's arguments fit one message",
        "'{0}' needs {1} words and {2} capabilities for its {3} alone; one message holds 132 words and 4 capabilities",
        "DotKernel.Ipc", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor Unsupported = new(
        "DK1005", "IPC methods are not generic and take no ref parameters",
        "'{0}' {1}",
        "DotKernel.Ipc", DiagnosticSeverity.Error, isEnabledByDefault: true);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var interfaces = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is InterfaceDeclarationSyntax,
            static (attributeContext, _) => (INamedTypeSymbol)attributeContext.TargetSymbol);
        context.RegisterSourceOutput(interfaces, static (output, type) => Generate(output, type));
    }

    private static void Generate(SourceProductionContext output, INamedTypeSymbol type)
    {
        var protocol = ProtocolOf(type);
        var methods = new List<(IMethodSymbol Method, ushort Id, List<Parameter> Parameters)>();
        var ids = new Dictionary<ushort, IMethodSymbol>();
        var valid = true;
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Ordinary))
        {
            var location = method.Locations.FirstOrDefault();
            if (method.IsGenericMethod)
            {
                output.ReportDiagnostic(Diagnostic.Create(Unsupported, location, method.Name, "is generic"));
                valid = false;
                continue;
            }

            if (method.ReturnType.ToDisplayString() != "DotKernel.Abi.Status")
            {
                output.ReportDiagnostic(Diagnostic.Create(NotStatus, location, method.Name, method.ReturnType.ToDisplayString()));
                valid = false;
            }

            var id = IdOf(method);
            if (id == null)
            {
                output.ReportDiagnostic(Diagnostic.Create(BadId, location, method.Name, "has no [IpcMethod(id)]"));
                valid = false;
            }
            else if (ids.TryGetValue(id.Value, out var other))
            {
                output.ReportDiagnostic(Diagnostic.Create(BadId, location, method.Name, $"has the same id ({id}) as '{other.Name}'"));
                valid = false;
            }
            else
            {
                ids[id.Value] = method;
            }

            var parameters = new List<Parameter>();
            foreach (var parameter in method.Parameters)
            {
                if (parameter.RefKind is RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter)
                {
                    output.ReportDiagnostic(Diagnostic.Create(Unsupported, parameter.Locations.FirstOrDefault() ?? location, parameter.Name, "is passed by reference; use a value or an out parameter"));
                    valid = false;
                    continue;
                }

                var kind = KindOf(parameter.Type, parameter.RefKind == RefKind.Out);
                if (kind == null)
                {
                    output.ReportDiagnostic(Diagnostic.Create(UnsupportedType, parameter.Locations.FirstOrDefault() ?? location, parameter.Name, parameter.Type.ToDisplayString()));
                    valid = false;
                    continue;
                }

                parameters.Add(new Parameter(parameter.Name, parameter.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), kind, parameter.RefKind == RefKind.Out));
            }

            Check(output, method, location, parameters.Where(p => !p.IsOut).ToList(), "arguments", ref valid);
            Check(output, method, location, parameters.Where(p => p.IsOut).ToList(), "out values", ref valid);
            if (id != null)
                methods.Add((method, id.Value, parameters));
        }

        if (!valid)
            return;

        var name = type.Name.Length > 1 && type.Name[0] == 'I' && char.IsUpper(type.Name[1]) ? type.Name.Substring(1) : type.Name;
        var access = type.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";
        var ns = type.ContainingNamespace.IsGlobalNamespace ? null : type.ContainingNamespace.ToDisplayString();
        var interfaceName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated/> by DotKernel.IpcGenerator (#46): do not edit.");
        source.AppendLine("#nullable disable");
        if (ns != null)
            source.AppendLine($"namespace {ns}").AppendLine("{");

        source.AppendLine($"    /// <summary>Calls {type.Name} in another process through an endpoint (protocol {protocol}).</summary>");
        source.AppendLine($"    {access} sealed class {name}Proxy : {interfaceName}");
        source.AppendLine("    {");
        source.AppendLine("        private readonly global::DotKernel.Ipc.Endpoint _endpoint;");
        source.AppendLine();
        source.AppendLine($"        public {name}Proxy(global::DotKernel.Ipc.Endpoint endpoint) => _endpoint = endpoint;");
        foreach (var (method, id, parameters) in methods)
        {
            source.AppendLine();
            var signature = string.Join(", ", parameters.Select(p => (p.IsOut ? "out " : string.Empty) + p.Type + " " + Escape(p.Name)));
            source.AppendLine($"        public {Status} {method.Name}({signature})");
            source.AppendLine("        {");
            source.AppendLine("            var __request = new global::DotKernel.Ipc.IpcWriter();");
            foreach (var p in parameters.Where(p => !p.IsOut))
                source.AppendLine($"            {Write("__request", p)};");
            source.AppendLine($"            var __status = global::DotKernel.Ipc.IpcClient.Call(_endpoint, 0x{((uint)protocol << 16) | id:X8}UL, ref __request, out var __reply);");
            foreach (var p in parameters.Where(p => p.IsOut))
                source.AppendLine($"            {Escape(p.Name)} = default;");
            source.AppendLine($"            if (__status != {Status}.Ok)");
            source.AppendLine("                return __status;");
            foreach (var p in parameters.Where(p => p.IsOut))
                source.AppendLine($"            {Escape(p.Name)} = {Read("__reply", p)};");
            // A reply that failed carries only its status (#124): that status, unless it claims success.
            source.AppendLine($"            if (__reply.Failed && ({Status})__reply.Label == {Status}.Ok)");
            source.AppendLine($"                return {Status}.InvalidArgument;");
            source.AppendLine($"            return ({Status})__reply.Label;");
            source.AppendLine("        }");
        }

        source.AppendLine("    }");
        source.AppendLine();
        source.AppendLine($"    /// <summary>Serves {type.Name} to other processes: give it to IpcServer.Serve (protocol {protocol}).</summary>");
        source.AppendLine($"    {access} sealed class {name}Dispatcher : global::DotKernel.Ipc.IIpcDispatcher");
        source.AppendLine("    {");
        source.AppendLine($"        private readonly {interfaceName} _target;");
        source.AppendLine();
        source.AppendLine($"        public {name}Dispatcher({interfaceName} target) => _target = target;");
        source.AppendLine();
        source.AppendLine($"        public ushort Protocol => {protocol};");
        source.AppendLine();
        source.AppendLine($"        public {Status} Dispatch(ushort method, ref global::DotKernel.Ipc.IpcReader request, ref global::DotKernel.Ipc.IpcWriter reply)");
        source.AppendLine("        {");
        source.AppendLine("            switch (method)");
        source.AppendLine("            {");
        foreach (var (method, id, parameters) in methods)
        {
            source.AppendLine($"                case {id}:");
            source.AppendLine("                {");
            foreach (var p in parameters.Where(p => !p.IsOut))
                source.AppendLine($"                    var {Local(p)} = {Read("request", p)};");
            source.AppendLine("                    if (request.Failed)");
            source.AppendLine($"                        return {Status}.InvalidArgument;");
            var arguments = string.Join(", ", parameters.Select(p => p.IsOut ? "out var " + Local(p) : Local(p)));
            source.AppendLine($"                    var __status = _target.{method.Name}({arguments});");
            foreach (var p in parameters.Where(p => p.IsOut))
                source.AppendLine($"                    {Write("reply", p with { Name = Local(p) }, local: true)};");
            source.AppendLine("                    return __status;");
            source.AppendLine("                }");
        }

        source.AppendLine("                default:");
        source.AppendLine($"                    return {Status}.NotImplemented;");
        source.AppendLine("            }");
        source.AppendLine("        }");
        source.AppendLine("    }");
        if (ns != null)
            source.AppendLine("}");
        output.AddSource($"{type.ToDisplayString().Replace('<', '_').Replace('>', '_')}.Ipc.g.cs", source.ToString());
    }

    // The words and capabilities a method's fixed-size values need: one word per scalar, one for each string's or bytes'
    // length (their contents vary), one capability per handle.
    private static void Check(SourceProductionContext output, IMethodSymbol method, Location? location, List<Parameter> parameters, string what, ref bool valid)
    {
        var words = parameters.Count(p => p.Kind.Words > 0);
        var capabilities = parameters.Count(p => p.Kind.IsCapability);
        if (words <= MaxWords && capabilities <= MaxCapabilities)
            return;
        output.ReportDiagnostic(Diagnostic.Create(TooLarge, location, method.Name, words, capabilities, what));
        valid = false;
    }

    private static ushort ProtocolOf(INamedTypeSymbol type)
    {
        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != AttributeName)
                continue;
            foreach (var argument in attribute.NamedArguments)
            {
                if (argument.Key == "Protocol" && argument.Value.Value is ushort protocol)
                    return protocol;
            }
        }

        return 0;
    }

    private static ushort? IdOf(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == MethodAttributeName && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is ushort id)
                return id;
        }

        return null;
    }

    private static Kind? KindOf(ITypeSymbol type, bool isOut)
    {
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
        {
            var inner = KindOf(underlying, isOut);
            return inner == null ? null : inner with { EnumType = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) };
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_Boolean: return new Kind("Boolean", 1, false);
            case SpecialType.System_Char: return new Kind("Char", 1, false);
            case SpecialType.System_SByte: return new Kind("SByte", 1, false);
            case SpecialType.System_Byte: return new Kind("Byte", 1, false);
            case SpecialType.System_Int16: return new Kind("Int16", 1, false);
            case SpecialType.System_UInt16: return new Kind("UInt16", 1, false);
            case SpecialType.System_Int32: return new Kind("Int32", 1, false);
            case SpecialType.System_UInt32: return new Kind("UInt32", 1, false);
            case SpecialType.System_Int64: return new Kind("Int64", 1, false);
            case SpecialType.System_UInt64: return new Kind("UInt64", 1, false);
            case SpecialType.System_String: return new Kind("String", 1, false);
        }

        if (type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte })
            return new Kind("Bytes", 1, false);
        var name = type.OriginalDefinition.ToDisplayString();
        if (!isOut && name == "System.ReadOnlySpan<T>" && type is INamedTypeSymbol { TypeArguments.Length: 1 } span
            && span.TypeArguments[0].SpecialType == SpecialType.System_Byte)
            return new Kind("Bytes", 1, false);
        return name switch
        {
            "DotKernel.Ipc.Endpoint" => new Kind("Endpoint", 0, true),
            "DotKernel.Ipc.Notification" => new Kind("Notification", 0, true),
            "DotKernel.Ipc.MemoryObject" => new Kind("MemoryObject", 0, true),
            "DotKernel.Ipc.Capability" => new Kind("AnyCapability", 0, true),
            _ => null,
        };
    }

    private static string Write(string writer, Parameter p, bool local = false)
    {
        var value = local ? p.Name : Escape(p.Name);
        return p.Kind.EnumType == null
            ? $"{writer}.Write{p.Kind.Name}({value})"
            : $"{writer}.Write{p.Kind.Name}(({Underlying(p.Kind.Name)}){value})";
    }

    private static string Read(string reader, Parameter p) =>
        p.Kind.EnumType == null ? $"{reader}.Read{p.Kind.Name}()" : $"({p.Kind.EnumType}){reader}.Read{p.Kind.Name}()";

    private static string Underlying(string kind) => kind switch
    {
        "SByte" => "sbyte",
        "Byte" => "byte",
        "Int16" => "short",
        "UInt16" => "ushort",
        "Int32" => "int",
        "UInt32" => "uint",
        "Int64" => "long",
        _ => "ulong",
    };

    private static string Local(Parameter p) => "arg_" + p.Name;

    private static string Escape(string name) => Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None ? "@" + name : name;

    private sealed record Kind(string Name, int Words, bool IsCapability)
    {
        public string? EnumType { get; init; }
    }

    private sealed record Parameter(string Name, string Type, Kind Kind, bool IsOut);
}
