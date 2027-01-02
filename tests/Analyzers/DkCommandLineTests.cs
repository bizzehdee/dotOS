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
            Run(Parse("--root", "/r", "run", "--arch", "riscv64", "--scenario", "user-app", "--smp", "4")).Describe());
        Assert.Equal("build/run.sh --arch x64", Run(Parse("run", "--arch", "x64")).Describe());
    }

    [Fact]
    public void RunGivesTheMachineWhatItWasAskedFor()
    {
        Assert.Equal("build/run.sh --arch x64 --image /work/my.img --amd-iommu --deploy-port 4445 -- -smp 2 -display gtk -device 'qemu-xhci,id=dkusb,p2=8,p3=8'"
            + " -drive 'if=none,id=dk0,format=raw,file=/work/a=b.img' -device 'nvme,drive=dk0,serial=dk0' -netdev 'user,id=dk1' -device 'virtio-net-pci-non-transitional,netdev=dk1,iommu_platform=on'"
            + " -device 'usb-kbd,bus=dkusb.0'",
            Run(Parse("run", "--devices", "nvme=a=b.img,virtio-net,usb-kbd", "--arch", "x64", "--disk", "my.img", "--amd-iommu", "--window", "--smp", "2", "--deploy-port", "4445")).Describe());
        Assert.Equal("build/run.sh --arch arm64 --gdb-port 1234 -- -device 'ahci,id=dkahci' -drive 'if=none,id=dk0,driver=null-co,size=64M,read-zeroes=on,snapshot=on' -device 'ide-hd,bus=dkahci.0,drive=dk0'"
            + " -drive 'if=none,id=dk1,driver=null-co,size=64M,read-zeroes=on,snapshot=on' -device 'ide-hd,bus=dkahci.1,drive=dk1'",
            Run(Parse("run", "--arch", "arm64", "--gdb-port", "1234", "--devices", "sata,sata")).Describe());
    }

    /// <summary>Where the machine has no keyboard and mouse of its own, a window brings them, once.</summary>
    [Theory]
    [InlineData("x64", 0)]
    [InlineData("arm64", 1)]
    [InlineData("riscv64", 1)]
    public void AWindowComesWithSomethingToTypeWith(string arch, int count)
    {
        var line = Run(Parse("run", "--arch", arch, "--window")).Describe();
        Assert.Equal(count, line.Split("usb-kbd").Length - 1);
        Assert.Equal(count, line.Split("usb-mouse").Length - 1);
        Assert.Equal(1, Run(Parse("run", "--arch", arch, "--window", "--devices", "usb-kbd")).Describe().Split("usb-kbd").Length - 1);
    }

    [Fact]
    public void TheHelpNamesEveryDevice()
    {
        Assert.Contains(DkDevices.Known, DkCommandLine.Usage, StringComparison.Ordinal);
        foreach (var name in DkDevices.Known.Replace("[=FILE]", "", StringComparison.Ordinal).Split(", "))
            Assert.True(DkDevices.TryParse(name, out var devices, out _) && DkDevices.Arguments(devices, hasIommu: false).Count >= 2, name);
    }

    private static DkPlan Run(DkCommand command) => DkCommandLine.Run(command, path => "/work/" + path, "gtk");

    [Fact]
    public void DeployTakesAPackageAndAPort()
    {
        var command = Parse("deploy", "app.dkpkg");
        Assert.Equal(("app.dkpkg", DkCommandLine.DefaultDeployPort), (command.Package, command.DeployPort));
        Assert.Equal(5000, Parse("deploy", "--port", "5000", "app.dkpkg").DeployPort);
        Assert.Equal("build/run.sh --arch arm64 --deploy-port 4445", Run(Parse("run", "--arch", "arm64", "--deploy-port", "4445")).Describe());
    }

    [Fact]
    public void AProjectToPackageIsParsed()
    {
        static string Absolute(string path) => "/work/" + path;
        Assert.Equal("build/package.sh --arch all /work/Hello", DkCommandLine.Package(Parse("package", "Hello"), Absolute).Describe());
        Assert.Equal("build/package.sh --arch arm64 --version 1.2.0 --output '/work/a b.dkpkg' /work/Hello",
            DkCommandLine.Package(Parse("package", "--arch", "arm64", "Hello", "--version", "1.2.0", "--output", "a b.dkpkg"), Absolute).Describe());
        Assert.Equal("build/package.sh --arch all --configuration Debug /work/Hello", DkCommandLine.Package(Parse("package", "Hello", "--configuration", "Debug"), Absolute).Describe());
    }

    [Fact]
    public void AnAppToDebugIsParsed()
    {
        var command = Parse("debug", "my-app");
        Assert.Equal(("my-app", DkCommandLine.DefaultDebugPort, null, null), (command.App, command.DebugPort, command.Program, command.GdbArguments));
        command = Parse("debug", "--port", "5000", "--program", "a/b", "my-app", "--", "-i", "dap", "--port");
        Assert.Equal(("my-app", 5000, "a/b"), (command.App, command.DebugPort, command.Program));
        Assert.Equal(["-i", "dap", "--port"], command.GdbArguments);
        command = Parse("debug", "my-app", "--start", "--arguments", "a b", "--hand-over", "bin/x");
        Assert.True(command is { Start: true, Arguments: "a b", HandOver: "bin/x", GdbArguments: null });
        command = Parse("debug", "my-driver", "--outside", "--arch", "arm64");
        Assert.True(command is { Outside: true, Arch: "arm64", DebugPort: 1234 });
        Assert.True(Parse("deploy", "a", "--wait").Wait);
        Assert.True(Parse("run", "--arch", "arm64", "--deploy-port", "4445", "--unless-running").UnlessRunning);
        Assert.Equal("build/run.sh --arch arm64 --debug-port 4446", Run(Parse("run", "--arch", "arm64", "--debug-port", "4446")).Describe());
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
    [InlineData("--configuration must be", new[] { "package", "a", "--configuration", "debug" })]
    [InlineData("--configuration belongs to dk package", new[] { "image", "--configuration", "Debug" })]
    [InlineData("--version must be", new[] { "package", "a", "--version", "1.0.0-dev" })]
    [InlineData("dk package takes", new[] { "package", "a", "--smp", "2" })]
    [InlineData("--version belongs to dk package", new[] { "image", "--version", "1.0.0" })]
    [InlineData("--output belongs to dk package", new[] { "deploy", "a.dkpkg", "--output", "b" })]
    [InlineData("dk debug needs", new[] { "debug" })]
    [InlineData("'../app' cannot be the name", new[] { "debug", "../app" })]
    [InlineData("dk debug takes an app", new[] { "debug", "app", "--arch", "x64" })]
    [InlineData("unknown argument", new[] { "debug", "app", "other" })]
    [InlineData("--outside needs --arch", new[] { "debug", "app", "--outside" })]
    [InlineData("--outside needs --arch", new[] { "debug", "app", "--outside", "--arch", "all" })]
    [InlineData("--start is for an app", new[] { "debug", "app", "--outside", "--arch", "x64", "--start" })]
    [InlineData("--outside belongs to dk debug", new[] { "image", "--outside" })]
    [InlineData("--wait belongs to dk deploy", new[] { "debug", "app", "--wait" })]
    [InlineData("--arguments goes with --start", new[] { "debug", "app", "--arguments", "a" })]
    [InlineData("--arguments must be printable", new[] { "debug", "app", "--start", "--arguments", "a\nb" })]
    [InlineData("--hand-over starts no GDB", new[] { "debug", "app", "--hand-over", "a", "--", "-i", "dap" })]
    [InlineData("--start belongs to dk debug", new[] { "run", "--arch", "x64", "--start" })]
    [InlineData("--hand-over belongs to dk debug", new[] { "deploy", "a", "--hand-over", "b" })]
    [InlineData("--unless-running belongs to dk run", new[] { "debug", "a", "--unless-running" })]
    [InlineData("--unless-running needs", new[] { "run", "--arch", "x64", "--unless-running" })]
    [InlineData("--debug-port belongs to dk run", new[] { "debug", "app", "--debug-port", "4446" })]
    [InlineData("--program belongs to dk debug", new[] { "run", "--arch", "x64", "--program", "a" })]
    [InlineData("unknown argument", new[] { "run", "--arch", "x64", "--", "-i" })]
    [InlineData("--port belongs to dk deploy", new[] { "run", "--arch", "x64", "--port", "4445" })]
    [InlineData("there is no device 'floppy'; these there are: nvme[=FILE], ", new[] { "run", "--arch", "x64", "--devices", "nvme,floppy" })]
    [InlineData("there is no device ''", new[] { "run", "--arch", "x64", "--devices", "nvme," })]
    [InlineData("there is no device 'NVME'", new[] { "run", "--arch", "x64", "--devices", "NVME" })]
    [InlineData("'edu' takes no file", new[] { "run", "--arch", "x64", "--devices", "edu=a" })]
    [InlineData("'sata=' needs a file", new[] { "run", "--arch", "x64", "--devices", "sata=" })]
    [InlineData("'e1000e' is there twice", new[] { "run", "--arch", "x64", "--devices", "e1000e,edu,e1000e" })]
    [InlineData("there is room for 6 sata disks", new[] { "run", "--arch", "x64", "--devices", "sata,sata,sata,sata,sata,sata,sata" })]
    [InlineData("--devices needs a value", new[] { "run", "--arch", "x64", "--devices" })]
    [InlineData("--devices belongs to dk run", new[] { "image", "--devices", "nvme" })]
    [InlineData("--disk belongs to dk run", new[] { "package", "a", "--disk", "b" })]
    [InlineData("--window belongs to dk run", new[] { "debug", "a", "--window" })]
    [InlineData("--iommu belongs to dk run", new[] { "deploy", "a", "--iommu" })]
    [InlineData("--gdb-port must be a number", new[] { "run", "--arch", "x64", "--gdb-port", "0" })]
    [InlineData("--scenario boots an image of its own", new[] { "run", "--arch", "x64", "--disk", "a", "--scenario", "b" })]
    [InlineData("--gdb-port does not go with --disk", new[] { "run", "--arch", "x64", "--disk", "a", "--gdb-port", "1234" })]
    [InlineData("--amd-iommu is for x64 only", new[] { "run", "--arch", "arm64", "--amd-iommu" })]
    [InlineData("a machine has one IOMMU", new[] { "run", "--arch", "x64", "--iommu", "--amd-iommu" })]
    [InlineData("QEMU's riscv64 machine has no display", new[] { "run", "--arch", "riscv64", "--window", "--iommu" })]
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
