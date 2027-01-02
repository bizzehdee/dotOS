// Packs a VS Code extension into the file that VS Code installs (#210): a zip archive with a manifest of its own, made from the extension's package.json.
// Usage: dotnet run --file build/tools/Vsix.cs -- <directory of the extension> <licence> <output.vsix>
// The same input gives the same bytes. Nothing of Node.js is needed.
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

if (args is not [var directory, var licence, var output])
    return Fail("usage: Vsix.cs <directory of the extension> <licence> <output.vsix>");

using var package = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "package.json")));
string[] files = ["extension.js", "package.json", "README.md"];
foreach (var file in Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName))
{
    if (!files.Contains(file))
        return Fail($"'{file}' is no part of the extension: add it here, or take it out of {directory}");
}

XNamespace v = "http://schemas.microsoft.com/developer/vsx-schema/2011";
XNamespace t = "http://schemas.openxmlformats.org/package/2006/content-types";
var manifest = new XElement(v + "PackageManifest", new XAttribute("Version", "2.0.0"),
    new XElement(v + "Metadata",
        new XElement(v + "Identity", new XAttribute("Language", "en-US"), new XAttribute("Id", Text("name")), new XAttribute("Version", Text("version")), new XAttribute("Publisher", Text("publisher"))),
        new XElement(v + "DisplayName", Text("displayName")),
        new XElement(v + "Description", new XAttribute(XNamespace.Xml + "space", "preserve"), Text("description")),
        new XElement(v + "Categories", string.Join(",", package.RootElement.GetProperty("categories").EnumerateArray().Select(each => each.GetString()))),
        new XElement(v + "Properties", Property("Microsoft.VisualStudio.Code.Engine", package.RootElement.GetProperty("engines").GetProperty("vscode").GetString()!),
            Property("Microsoft.VisualStudio.Code.ExtensionKind", "workspace")),
        new XElement(v + "License", "extension/LICENSE.txt")),
    new XElement(v + "Installation", new XElement(v + "InstallationTarget", new XAttribute("Id", "Microsoft.VisualStudio.Code"))),
    new XElement(v + "Dependencies"),
    new XElement(v + "Assets", Asset("Microsoft.VisualStudio.Code.Manifest", "extension/package.json"), Asset("Microsoft.VisualStudio.Services.Content.Details", "extension/README.md"),
        Asset("Microsoft.VisualStudio.Services.Content.License", "extension/LICENSE.txt")));
var types = new XElement(t + "Types", new[] { (".json", "application/json"), (".js", "application/javascript"), (".md", "text/markdown"), (".txt", "text/plain"), (".vsixmanifest", "text/xml") }
    .Select(each => new XElement(t + "Default", new XAttribute("Extension", each.Item1), new XAttribute("ContentType", each.Item2))));

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
using (var archive = new ZipArchive(File.Create(output), ZipArchiveMode.Create))
{
    Add("extension.vsixmanifest", Xml(manifest));
    Add("[Content_Types].xml", Xml(types));
    foreach (var file in files)
        Add("extension/" + file, File.ReadAllBytes(Path.Combine(directory, file)));
    Add("extension/LICENSE.txt", File.ReadAllBytes(licence));

    void Add(string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(content);
    }
}

return 0;

string Text(string name) => package.RootElement.GetProperty(name).GetString()!;

XElement Property(string id, string value) => new(v + "Property", new XAttribute("Id", id), new XAttribute("Value", value));

XElement Asset(string type, string path) => new(v + "Asset", new XAttribute("Type", type), new XAttribute("Path", path), new XAttribute("Addressable", "true"));

static byte[] Xml(XElement root) => Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + root.ToString().ReplaceLineEndings("\n") + "\n");

static int Fail(string message)
{
    Console.Error.WriteLine("error: " + message);
    return 1;
}
