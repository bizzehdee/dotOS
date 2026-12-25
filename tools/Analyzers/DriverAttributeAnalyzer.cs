using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using DotKernel.Drivers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotKernel.Analyzers;

/// <summary>
/// The driver attributes checked at compile time (#50, plan §8.1), with the same rules the manifest is parsed with
/// (<see cref="DriverManifest"/>), so a driver that compiles gets a manifest the Device subsystem accepts:
/// DK2001 a [Driver] name or version it refuses; DK2002 a malformed match value; DK2003 more than one [Driver] class;
/// DK2004 a [Driver] class outside a Driver-kind project.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DriverAttributeAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "DotKernel.Drivers";
    private const string Namespace = "DotKernel.Drivers.";

    public static readonly DiagnosticDescriptor BadNameOrVersion = new(
        "DK2001", "A driver name or version the manifest refuses", "{0}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "A driver's name is 1-64 of a-z, 0-9 and '-', starting and ending with a letter or digit; its version is major.minor.patch.");

    public static readonly DiagnosticDescriptor BadMatch = new(
        "DK2002", "A malformed match value", "'{0}' is not a valid match key", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "ACPI ids are 7 or 8 of A-Z and 0-9, device-tree compatibles 1-64 of a-z, 0-9 and , . _ + -, filesystem formats 1-16 of a-z and 0-9.");

    public static readonly DiagnosticDescriptor TwoDrivers = new(
        "DK2003", "More than one [Driver] class", "'{0}' is a second [Driver] class; a driver package has exactly one", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public static readonly DiagnosticDescriptor NotADriverProject = new(
        "DK2004", "A [Driver] class outside a Driver-kind project", "'{0}' is marked [Driver] in a project of kind '{1}'; set DotKernelKind to Driver",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [BadNameOrVersion, BadMatch, TwoDrivers, NotADriverProject];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            start.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.DotKernelKind", out var kind);
            var drivers = new List<INamedTypeSymbol>();
            var gate = new object();
            start.RegisterSymbolAction(symbolContext =>
            {
                var type = (INamedTypeSymbol)symbolContext.Symbol;
                var isDriver = false;
                foreach (var attribute in type.GetAttributes())
                {
                    var name = attribute.AttributeClass?.ToDisplayString() ?? string.Empty;
                    if (!name.StartsWith(Namespace, System.StringComparison.Ordinal))
                        continue;
                    var location = attribute.ApplicationSyntaxReference?.GetSyntax(symbolContext.CancellationToken).GetLocation() ?? type.Locations.FirstOrDefault();
                    if (name == Namespace + "DriverAttribute")
                    {
                        isDriver = true;
                        CheckDriver(symbolContext, attribute, location);
                    }
                    else
                    {
                        CheckMatch(symbolContext, name.Substring(Namespace.Length), attribute, location);
                    }
                }

                if (!isDriver)
                    return;
                if (kind != "Driver")
                    symbolContext.ReportDiagnostic(Diagnostic.Create(NotADriverProject, type.Locations.FirstOrDefault(), type.Name, kind ?? string.Empty));
                lock (gate)
                    drivers.Add(type);
            }, SymbolKind.NamedType);
            start.RegisterCompilationEndAction(end =>
            {
                var sorted = drivers.OrderBy(d => d.ToDisplayString(), System.StringComparer.Ordinal).ToList();
                for (var i = 1; i < sorted.Count; i++)
                    end.ReportDiagnostic(Diagnostic.Create(TwoDrivers, sorted[i].Locations.FirstOrDefault(), sorted[i].Name));
            });
        });
    }

    private static void CheckDriver(SymbolAnalysisContext context, AttributeData attribute, Location? location)
    {
        var name = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
        if (name == null || !DriverManifest.IsValidName(name))
            context.ReportDiagnostic(Diagnostic.Create(BadNameOrVersion, location, $"'{name}' is not a valid driver name"));
        foreach (var named in attribute.NamedArguments)
        {
            if (named.Key == "Version" && !(named.Value.Value is string version && DriverManifest.IsValidVersion(version)))
                context.ReportDiagnostic(Diagnostic.Create(BadNameOrVersion, location, $"'{named.Value.Value}' is not a major.minor.patch version"));
        }
    }

    // The match attributes that take text; the numeric ones cannot be malformed.
    private static void CheckMatch(SymbolAnalysisContext context, string attribute, AttributeData data, Location? location)
    {
        var prefix = attribute switch
        {
            "MatchAcpiAttribute" => "acpi:",
            "MatchDeviceTreeAttribute" => "dt:",
            "MatchFileSystemAttribute" => "fs:",
            "MatchVolumeTypeAttribute" => "fs-type:",
            "MatchBusAttribute" => "bus:",
            _ => null,
        };
        if (prefix == null || data.ConstructorArguments.Length != 1)
            return;
        var key = prefix + (data.ConstructorArguments[0].Value as string);
        if (!DriverManifest.IsValidMatch(key))
            context.ReportDiagnostic(Diagnostic.Create(BadMatch, location, key));
    }
}
