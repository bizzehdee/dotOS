using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using DotOS.ApiNative;
using DotOS.ConfigSubsystem;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace DotOS.Analyzers;

/// <summary>
/// An app's manifest checked as it is built (#201), with the code that the system reads it with (<see cref="AppManifest"/>, <see cref="AppPolicy"/> and <see cref="SettingSchema"/>).
/// <c>AppManifest.targets</c> gives the analyzers the manifest and the project file. DK3001 to DK3009 are for what a property says, each for one of them; DK3010 for a property that
/// does not exist.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AppManifestAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "DotOS.Apps";
    private const string Prefix = "DotOS";
    private const string ListenKey = "listen";
    private const string SettingStart = "config.";

    public static readonly DiagnosticDescriptor BadServices = Rule("DK3001", "DotOSServices");
    public static readonly DiagnosticDescriptor BadNetwork = Rule("DK3002", "DotOSNetwork");
    public static readonly DiagnosticDescriptor BadListen = Rule("DK3003", "DotOSListen");
    public static readonly DiagnosticDescriptor BadData = Rule("DK3004", "DotOSData");
    public static readonly DiagnosticDescriptor BadMemory = Rule("DK3005", "DotOSMemoryMiB");
    public static readonly DiagnosticDescriptor BadThreads = Rule("DK3006", "DotOSThreads");
    public static readonly DiagnosticDescriptor BadCapabilities = Rule("DK3007", "DotOSCapabilities");
    public static readonly DiagnosticDescriptor BadRestart = Rule("DK3008", "DotOSRestart");
    public static readonly DiagnosticDescriptor BadSettings = Rule("DK3009", "DotOSSettings");

    public static readonly DiagnosticDescriptor UnknownProperty = new(
        "DK3010", "A property that does not exist", "'{0}' is no property of a dotOS project", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
        description: "Names that begin with DotOS are the SDK's own. One that it does not know has no effect.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    // The properties by their keys in the manifest.
    private static readonly Dictionary<string, (string Property, DiagnosticDescriptor Rule)> s_keys = new()
    {
        ["services"] = ("DotOSServices", BadServices),
        ["network"] = ("DotOSNetwork", BadNetwork),
        [ListenKey] = ("DotOSListen", BadListen),
        ["data"] = ("DotOSData", BadData),
        ["memory_mib"] = ("DotOSMemoryMiB", BadMemory),
        ["threads"] = ("DotOSThreads", BadThreads),
        ["capabilities"] = ("DotOSCapabilities", BadCapabilities),
        ["restart"] = ("DotOSRestart", BadRestart),
    };

    private static readonly (string Property, DiagnosticDescriptor Rule) s_settings = ("DotOSSettings", BadSettings);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [BadServices, BadNetwork, BadListen, BadData, BadMemory, BadThreads, BadCapabilities, BadRestart, BadSettings, UnknownProperty];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(Check);
    }

    private static DiagnosticDescriptor Rule(string id, string property) =>
        new(id, $"A value of {property} that the system refuses", "{0}: {1}", Category, DiagnosticSeverity.Error, isEnabledByDefault: true,
            description: $"{property} goes into the app's manifest, and the system does not start an app whose manifest is wrong or asks for more than it allows.",
            customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static void Check(CompilationAnalysisContext context)
    {
        var projects = new List<(AdditionalText File, SourceText Text, List<XElement> Properties)>();
        string? manifest = null;
        foreach (var file in context.Options.AdditionalFiles)
        {
            var text = file.GetText(context.CancellationToken);
            if (text == null)
                continue;
            if (file.Path.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase))
                manifest = text.ToString();
            else if (file.Path.EndsWith("proj", StringComparison.OrdinalIgnoreCase) || file.Path.EndsWith(".props", StringComparison.OrdinalIgnoreCase))
                projects.Add((file, text, Properties(text)));
        }

        foreach (var (file, text, properties) in projects)
        {
            foreach (var property in properties.Where(property => IsUnknown(property.Name.LocalName)))
                context.ReportDiagnostic(Diagnostic.Create(UnknownProperty, At(file, text, property), property.Name.LocalName));
        }

        if (manifest == null)
            return;
        foreach (var (property, rule, problem) in Problems(manifest))
        {
            var place = projects.SelectMany(project => project.Properties.Where(each => each.Name.LocalName == property).Select(each => At(project.File, project.Text, each))).LastOrDefault();
            context.ReportDiagnostic(Diagnostic.Create(rule, place ?? Location.None, property, problem));
        }
    }

    private static bool IsUnknown(string name) =>
        name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && !name.Equals("DotOSKind", StringComparison.OrdinalIgnoreCase)
            && !name.Equals(s_settings.Property, StringComparison.OrdinalIgnoreCase) && !s_keys.Values.Any(each => each.Property.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>What is wrong, each line for itself, so that it is known whose it is; then what only the whole shows.</summary>
    private static IEnumerable<(string Property, DiagnosticDescriptor Rule, string Problem)> Problems(string manifest)
    {
        var isRight = true;
        foreach (var line in manifest.Split('\n').Select(line => line.Trim()).Where(line => line.Length != 0))
        {
            var key = line.Split('=')[0].Trim();
            var (property, rule) = s_keys.TryGetValue(key, out var found) ? found : s_settings;
            var problem = key.StartsWith(SettingStart, StringComparison.Ordinal) ? null : Problem(line, key);
            if (problem == null)
                continue;
            isRight = false;
            yield return (property, rule, problem);
        }

        if (!SettingSchema.TryParse(manifest, out _, out var wrong))
            yield return (s_settings.Property, s_settings.Rule, wrong);
        else if (manifest.Length > AppManifest.MaxBytes)
            yield return (s_settings.Property, s_settings.Rule, $"the manifest has {manifest.Length} bytes, over the {AppManifest.MaxBytes} that the system reads");
        else if (isRight && !AppManifest.TryParse(manifest, out var whole, out wrong))
            yield return whole.Ports.Length != 0 ? ("DotOSListen", BadListen, wrong) : (s_settings.Property, s_settings.Rule, wrong);
    }

    private static string? Problem(string line, string key)
    {
        if (line.IndexOfAny([';', '#']) is var comment and >= 0)
            return $"'{line[comment]}' begins a comment in a manifest, and what follows it is lost; a list has commas";
        // Ports need someone who may connect to them, which the whole manifest shows.
        return !AppManifest.TryParse(key == ListenKey ? "network = machine\n" + line : line, out var parsed, out var problem) ? problem : AppPolicy.Refusal(parsed);
    }

    private static List<XElement> Properties(SourceText text)
    {
        try
        {
            var root = XDocument.Load(new StringReader(text.ToString()), LoadOptions.SetLineInfo).Root;
            return root == null ? [] : [.. root.Descendants().Where(element => element.Parent?.Name.LocalName == "PropertyGroup")];
        }
        catch (XmlException)
        {
            // MSBuild says what is wrong with it.
            return [];
        }
    }

    private static Location At(AdditionalText file, SourceText text, IXmlLineInfo element)
    {
        var name = ((XElement)element).Name.LocalName;
        var start = new LinePosition(element.LineNumber - 1, element.LinePosition - 1);
        var end = new LinePosition(start.Line, start.Character + name.Length);
        var lines = new LinePositionSpan(start, end);
        return Location.Create(file.Path, text.Lines.GetTextSpan(lines), lines);
    }
}
