using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DotOS.Tests.Integration.Infrastructure;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>What VS Code finds in the repository (#190): tasks that the build scripts can do, and a solution with every project.</summary>
public sealed class WorkspaceFilesTests
{
    private static string Root => RepositoryLayout.RepositoryRoot;

    [Fact]
    public void EveryTaskIsOneThatItsScriptKnows()
    {
        using var file = Read("tasks.json");
        var choices = file.RootElement.GetProperty("inputs").EnumerateArray().ToDictionary(each => $"${{input:{each.GetProperty("id").GetString()}}}",
            each => each.GetProperty("options").EnumerateArray().Select(option => option.GetString()!).ToArray());
        var tasks = file.RootElement.GetProperty("tasks").EnumerateArray().ToList();
        Assert.NotEmpty(tasks);
        foreach (var task in tasks)
        {
            var label = task.GetProperty("label").GetString();
            var command = task.GetProperty("command").GetString()!;
            Assert.StartsWith("${workspaceFolder}/build/", command);
            var script = Path.Combine(Root, command["${workspaceFolder}/".Length..]);
            Assert.True(File.Exists(script), $"{label}: {script} is not there");
            var text = File.ReadAllText(script);
            foreach (var argument in task.GetProperty("args").EnumerateArray().SelectMany(each => choices.GetValueOrDefault(each.GetString()!, [each.GetString()!])))
                Assert.True(Regex.IsMatch(text, $@"(^|[\s|]){Regex.Escape(argument)}($|[\s|)\\])", RegexOptions.Multiline), $"{label}: {Path.GetFileName(script)} does not know '{argument}'");
            Assert.False(task.TryGetProperty("runOptions", out _), $"{label}: it may start by itself");
        }
    }

    [Fact]
    public void NoFileNamesAPathOfOneMachine()
    {
        foreach (var path in Directory.GetFiles(Path.Combine(Root, ".vscode")).Append(Path.Combine(Root, "dotOS.slnx")))
            Assert.DoesNotMatch("""["'](/(?!/)[a-z]+/|[A-Za-z]:\\|~/)""", Regex.Replace(File.ReadAllText(path), "Folder Name=\"[^\"]*\"", ""));
    }

    [Fact]
    public void TheSolutionHasEveryProject()
    {
        using var settings = Read("settings.json");
        var solution = XDocument.Load(Path.Combine(Root, settings.RootElement.GetProperty("dotnet.defaultSolution").GetString()!));
        var listed = solution.Descendants("Project").Select(each => (string)each.Attribute("Path")!).Order(StringComparer.Ordinal).ToList();
        // Templates are not projects yet, and the one in build only fetches the compiler.
        var there = new[] { "samples", "sdk", "src", "tests", "tools" }.SelectMany(each => Directory.EnumerateFiles(Path.Combine(Root, each), "*.csproj", SearchOption.AllDirectories))
            .Select(each => Path.GetRelativePath(Root, each).Replace('\\', '/')).Where(each => !each.StartsWith("sdk/templates/", StringComparison.Ordinal) && !Regex.IsMatch(each, "/(bin|obj)/"))
            .Order(StringComparer.Ordinal).ToList();
        Assert.Equal(there, listed);
    }

    /// <summary>Without it the language server shows no errors; a build must not get it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyAnEditorGetsTheExtraReference(bool isEditor)
    {
        var result = await ExternalProcess.RunAsync("dotnet", ["msbuild", Path.Combine(Root, "src", "User", "Runtime", "DotOS.Runtime.csproj"), "-nologo", "-nodeReuse:false", "-t:AddEditorReference",
            "-getItem:ReferencePathWithRefAssemblies", $"-p:DesignTimeBuild={(isEditor ? "true" : "false")}"], Root, TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
        Assert.True(result.ExitCode == 0, result.Transcript);
        Assert.True(result.StandardOutput.Contains("for_the_editor_only", StringComparison.Ordinal) == isEditor, result.Transcript);
    }

    private static JsonDocument Read(string name) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, ".vscode", name)));
}
