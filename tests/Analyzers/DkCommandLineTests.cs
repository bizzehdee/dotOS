using System.Xml.Linq;
using DotOS.Tools.Dk;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>The dk tool's arguments (#47): what each command runs, and what it refuses before any script sees it.</summary>
public sealed class DkCommandLineTests
{
    [Fact]
    public void ImageRunsTheBuildWithEachAppAdded()
    {
        var command = Parse("image", "--arch", "arm64", "--app", "a", "--print");
        Assert.True(command.Print);
        var plan = DkCommandLine.Image(command, [("Hello", "/work/Hello"), ("tool.two", "/work/Two/")]);
        Assert.Equal("DK_APPS='Hello=/work/Hello tool.two=/work/Two' build/build.sh --arch arm64", plan.Describe());
    }

    [Fact]
    public void ImageBuildsEveryArchitectureByDefault() =>
        Assert.Equal("build/build.sh --arch all", DkCommandLine.Image(Parse("image"), []).Describe());

    [Fact]
    public void RunBootsTheImageWithItsOptions()
    {
        Assert.Equal("build/run.sh --arch riscv64 --scenario user-app -- -smp 4",
            DkCommandLine.Run(Parse("--root", "/r", "run", "--arch", "riscv64", "--scenario", "user-app", "--smp", "4")).Describe());
        Assert.Equal("build/run.sh --arch x64", DkCommandLine.Run(Parse("run", "--arch", "x64")).Describe());
    }

    [Fact]
    public void DeployTakesAPackageAndAPort()
    {
        var command = Parse("deploy", "app.dkpkg");
        Assert.Equal(("app.dkpkg", DkCommandLine.DefaultDeployPort), (command.Package, command.DeployPort));
        Assert.Equal(5000, Parse("deploy", "--port", "5000", "app.dkpkg").DeployPort);
        Assert.Equal("build/run.sh --arch arm64 --deploy-port 4445", DkCommandLine.Run(Parse("run", "--arch", "arm64", "--deploy-port", "4445")).Describe());
    }

    [Fact]
    public void AProjectToPackageIsParsed()
    {
        static string Absolute(string path) => "/work/" + path;
        Assert.Equal("build/package.sh --arch all /work/Hello", DkCommandLine.Package(Parse("package", "Hello"), Absolute).Describe());
        Assert.Equal("build/package.sh --arch arm64 --version 1.2.0 --output '/work/a b.dkpkg' /work/Hello",
            DkCommandLine.Package(Parse("package", "--arch", "arm64", "Hello", "--version", "1.2.0", "--output", "a b.dkpkg"), Absolute).Describe());
    }

    [Fact]
    public void AnAppToDebugIsParsed()
    {
        var command = Parse("debug", "my-app");
        Assert.Equal(("my-app", DkCommandLine.DefaultDebugPort, null, null), (command.App, command.DebugPort, command.Program, command.GdbArguments));
        command = Parse("debug", "--port", "5000", "--program", "a/b", "my-app", "--", "-i", "dap", "--port");
        Assert.Equal(("my-app", 5000, "a/b"), (command.App, command.DebugPort, command.Program));
        Assert.Equal(["-i", "dap", "--port"], command.GdbArguments);
        Assert.Equal("build/run.sh --arch arm64 --debug-port 4446", DkCommandLine.Run(Parse("run", "--arch", "arm64", "--debug-port", "4446")).Describe());
    }

    [Theory]
    [InlineData("dk deploy needs a package", new[] { "deploy" })]
    [InlineData("unknown argument", new[] { "deploy", "a.dkpkg", "b.dkpkg" })]
    [InlineData("dk deploy takes a package", new[] { "deploy", "a.dkpkg", "--arch", "x64" })]
    [InlineData("--port must be", new[] { "deploy", "a.dkpkg", "--port", "65536" })]
    [InlineData("--deploy-port must be", new[] { "run", "--arch", "x64", "--deploy-port", "1,x=y" })]
    [InlineData("--deploy-port belongs to dk run", new[] { "image", "--deploy-port", "4445" })]
    [InlineData("dk package needs", new[] { "package" })]
    [InlineData("unknown argument", new[] { "package", "a", "b" })]
    [InlineData("--arch must be", new[] { "package", "a", "--arch", "mips" })]
    [InlineData("--version must be", new[] { "package", "a", "--version", "1.0" })]
    [InlineData("--version must be", new[] { "package", "a", "--version", "1.0.0-dev" })]
    [InlineData("dk package takes", new[] { "package", "a", "--smp", "2" })]
    [InlineData("--version belongs to dk package", new[] { "image", "--version", "1.0.0" })]
    [InlineData("--output belongs to dk package", new[] { "deploy", "a.dkpkg", "--output", "b" })]
    [InlineData("dk debug needs", new[] { "debug" })]
    [InlineData("'../app' cannot be the name", new[] { "debug", "../app" })]
    [InlineData("dk debug takes an app", new[] { "debug", "app", "--arch", "x64" })]
    [InlineData("unknown argument", new[] { "debug", "app", "other" })]
    [InlineData("--debug-port belongs to dk run", new[] { "debug", "app", "--debug-port", "4446" })]
    [InlineData("--program belongs to dk debug", new[] { "run", "--arch", "x64", "--program", "a" })]
    [InlineData("unknown argument", new[] { "run", "--arch", "x64", "--", "-i" })]
    [InlineData("--port belongs to dk deploy", new[] { "run", "--arch", "x64", "--port", "4445" })]
    [InlineData("no command", new string[0])]
    [InlineData("unknown command", new[] { "flash" })]
    [InlineData("unknown argument", new[] { "image", "--force" })]
    [InlineData("unknown argument", new[] { "image", "run" })]
    [InlineData("--arch needs a value", new[] { "image", "--arch" })]
    [InlineData("--arch must be", new[] { "image", "--arch", "mips" })]
    [InlineData("dk run needs --arch", new[] { "run" })]
    [InlineData("dk run needs --arch", new[] { "run", "--arch", "all" })]
    [InlineData("--smp must be", new[] { "run", "--arch", "x64", "--smp", "0" })]
    [InlineData("--smp must be", new[] { "run", "--arch", "x64", "--smp", "-4" })]
    [InlineData("--scenario must be", new[] { "run", "--arch", "x64", "--scenario", "../x" })]
    [InlineData("--app belongs to dk image", new[] { "run", "--arch", "x64", "--app", "a" })]
    [InlineData("--smp and --scenario belong to dk run", new[] { "image", "--smp", "2" })]
    public void RefusesWhatItDoesNotUnderstand(string expected, string[] args)
    {
        Assert.False(DkCommandLine.TryParse(args, out var command, out var error));
        Assert.Null(command);
        Assert.StartsWith(expected, error);
    }

    [Theory]
    [InlineData("init", "/w/a", "already a program")]
    [InlineData("Hello-App", "/w/a", "already a program")]
    [InlineData("-x", "/w/a", "must be letters")]
    [InlineData("a b", "/w/a", "must be letters")]
    [InlineData("a;rm", "/w/a", "must be letters")]
    [InlineData("ok", "relative/dir", "must be a full path")]
    [InlineData("ok", "/w/with space", "must be a full path")]
    [InlineData("ok", "/w/x=y", "must be a full path")]
    public void RefusesAnAppWhoseNameOrDirectoryWouldReachTheScriptUnsafely(string name, string directory, string expected)
    {
        Assert.False(DkCommandLine.TryCheckApp(name, directory, out var error));
        Assert.Contains(expected, error);
        Assert.Throws<ArgumentException>(() => DkCommandLine.Image(Parse("image"), [(name, directory)]));
    }

    [Fact]
    public void RefusesTwoAppsWithOneName() =>
        Assert.Throws<ArgumentException>(() => DkCommandLine.Image(Parse("image"), [("A", "/w/a"), ("a", "/w/b")]));

    [Fact]
    public void FindsTheCheckoutFromTheOptionTheEnvironmentOrAbove()
    {
        var checkouts = new HashSet<string> { "/opt/dk", "/home/me/dk", "/env/dk" };
        Assert.Equal("/opt/dk", DkCommandLine.FindRoot("/opt/dk", "/env/dk", "/home/me/dk/apps", checkouts.Contains));
        Assert.Equal("/env/dk", DkCommandLine.FindRoot(null, "/env/dk", "/home/me/dk/apps", checkouts.Contains));
        Assert.Equal("/home/me/dk", DkCommandLine.FindRoot(null, null, "/home/me/dk/apps/x", checkouts.Contains));
        Assert.Null(DkCommandLine.FindRoot("/nope", null, "/home/me/dk/apps", checkouts.Contains));
        Assert.Null(DkCommandLine.FindRoot(null, null, "/elsewhere", checkouts.Contains));
    }

    [Fact]
    public void TheTemplatesPinTheTestsXunitThroughATokenAndEveryXmlFileParses()
    {
        var root = RepositoryRoot();
        var templates = Path.Combine(root, "sdk", "templates");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "sdk"), "*", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(Path.Combine(root, "samples"), "*", SearchOption.AllDirectories))
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                     .Where(f => f.EndsWith("proj") || f.EndsWith(".props") || f.EndsWith(".targets") || f.EndsWith(".config")))
            _ = XDocument.Load(file);
        foreach (var project in Directory.EnumerateFiles(templates, "*.Tests.csproj", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(project);
            Assert.Contains("Version=\"DK_XUNIT_VERSION\"", text);
            Assert.Contains("Version=\"DK_SDK_VERSION\"", text);
        }
    }

    private static DkCommand Parse(params string[] args)
    {
        Assert.True(DkCommandLine.TryParse(args, out var command, out var error), error);
        return command!;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "Kernel")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("the repository root was not found above the test's directory");
    }
}
