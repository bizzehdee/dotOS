using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.ShellSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>The shell's <c>pkg</c> and <c>run</c> (#78) against a fake Package: what each asks for and what it prints.</summary>
public sealed class PackageCommandsTests
{
    private readonly FakePackages _packages = new();
    private readonly List<string> _lines = [];
    private readonly List<string> _started = [];
    private readonly PackageCommands _commands;
    private int _open;
    private Status _start;

    public PackageCommandsTests() => _commands = new PackageCommands(_packages, Open, _ => _open--, Start, null!, _lines.Add);

    [Fact]
    public void InstallOpensTheFileAndClosesItWhateverComesOfIt()
    {
        Assert.Equal(["there is no /nothing"], Run("pkg", "install", "/nothing"));
        Assert.Equal(["installed greeter 1.0.0"], Run("pkg", "install", "/Volumes/a", "disk/it.dkpkg"));
        Assert.Equal("/Volumes/a disk/it.dkpkg", _opened);
        _packages.Status = Status.MissingRights;
        _packages.Problem = "it is signed with another key";
        Assert.Equal([$"not installed: it is signed with another key (status {(ulong)Status.MissingRights})"], Run("pkg", "install", "/x"));
        Assert.Equal(0, _open);
    }

    [Theory]
    [InlineData("yes", "uninstall greeter True", "removed greeter and its data")]
    [InlineData("no", "uninstall greeter False", "removed greeter; its data is still in /Data/greeter")]
    [InlineData("", null, "greeter stays installed")]
    [InlineData("y", null, "greeter stays installed")]
    [InlineData("pkg list", null, "greeter stays installed")]
    public void UninstallAsksAndTakesOnlyAClearAnswer(string answer, string? asked, string said)
    {
        Run("pkg", "uninstall", "greeter");
        Assert.StartsWith("remove what greeter has in /Data too?", Assert.Single(_lines));
        Assert.Empty(_packages.Asked);
        _lines.Clear();
        Assert.True(_commands.Answer(answer));
        Assert.Equal([said], _lines);
        Assert.Equal(asked == null ? [] : [asked], _packages.Asked);
        // The question is asked once.
        Assert.False(_commands.Answer("yes"));
    }

    [Fact]
    public void WhatIsNotInstalledIsNotAskedAbout()
    {
        Assert.Equal(["no installed app is called other"], Run("pkg", "uninstall", "other"));
        Assert.False(_commands.Answer("yes"));
    }

    [Fact]
    public void TheSystemsAreShownAndChangePlaces()
    {
        _packages.System = ("", null);
        Assert.Equal(["the system that starts is the one that the disk was written with"], Run("pkg", "system"));
        Assert.Equal(["there is no other system to go back to"], Run("pkg", "system", "rollback"));
        _packages.System = ("1.0.0", "");
        Assert.Equal(["the system that starts is 1.0.0, and before it was the one that the disk was written with"], Run("pkg", "system"));
        Assert.Equal(["after a restart the system is the one that the disk was written with again"], Run("pkg", "system", "rollback"));
        _packages.System = ("1.0.0", "1.1.0");
        Assert.Equal(["after a restart the system is 1.1.0 again"], Run("pkg", "system", "rollback"));
        _packages.Status = Status.NotImplemented;
        Assert.Equal(["this machine does not start from the system volume, so no system can be installed there"], Run("pkg", "system"));
        Assert.Equal(["this machine does not start from the system volume, so no system can be installed there"], Run("pkg", "system", "rollback"));
        Assert.StartsWith("usage: ", Assert.Single(Run("pkg", "system", "other")));
    }

    [Fact]
    public void ListAndRollbackSayTheVersions()
    {
        Assert.Equal(["greeter 1.1.0, and 1.0.0 to roll back to"], Run("pkg", "list"));
        Assert.Equal(["greeter is 1.0.0 again"], Run("pkg", "rollback", "greeter"));
        _packages.Status = Status.NotFound;
        Assert.Equal(["no version of greeter came before this one"], Run("pkg", "rollback", "greeter"));
        Assert.Equal(["no app is installed"], Run("pkg", "list"));
        Assert.StartsWith("usage:", Assert.Single(Run("pkg")));
        Assert.StartsWith("usage:", Assert.Single(Run("pkg", "uninstall")));
    }

    [Fact]
    public void RunPassesTheArguments()
    {
        _lines.Clear();
        _commands.Start(["run", "greeter", "a", "b"]);
        _commands.Start(["run", "greeter"]);
        Assert.Equal(["greeter|a b", "greeter|"], _started);
        _start = Status.NotFound;
        _commands.Start(["run", "other"]);
        _commands.Start(["run"]);
        Assert.Equal(["started greeter", "started greeter", "no app is called other", "usage: run <app> [arguments]"], _lines);
    }

    private string _opened = "";

    private List<string> Run(params string[] words)
    {
        _lines.Clear();
        _commands.Run(words);
        return _lines;
    }

    private Status Open(string path, out Endpoint file)
    {
        file = default;
        _opened = path;
        if (path == "/nothing")
            return Status.NotFound;
        _open++;
        return Status.Ok;
    }

    private Status Start(string name, string arguments)
    {
        _started.Add(name + "|" + arguments);
        return _start;
    }

    private sealed class FakePackages : PlayedPackages
    {
        public (string Version, string? Previous) System { get; set; }

        public override Status SystemVersions(out string version, out bool hasPrevious, out string previous)
        {
            (version, hasPrevious, previous) = (System.Version, System.Previous != null, System.Previous ?? "");
            return Status;
        }

        public override Status RollbackSystem(out string version)
        {
            version = System.Previous ?? "";
            return System.Previous == null && Status == Status.Ok ? Status.NotFound : Status;
        }

        public Status Status { get; set; }

        public string Problem { get; set; } = "";

        public List<string> Asked { get; } = [];

        public override Status Install(Endpoint file, out string name, out string version, out string problem)
        {
            (name, version, problem) = ("greeter", "1.0.0", Problem);
            return Status;
        }

        public override Status Rollback(string name, out string version)
        {
            version = "1.0.0";
            return Status;
        }

        public override Status Uninstall(string name, bool withData)
        {
            Asked.Add($"uninstall {name} {withData}");
            return Status;
        }

        public override Status At(uint index, out string name, out string version, out string previous)
        {
            (name, version, previous) = ("greeter", "1.1.0", "1.0.0");
            return index == 0 ? Status : Status.NotFound;
        }

        public override Status Program(string name, out MemoryObject program)
        {
            program = default;
            return Status.MissingRights;
        }

        public override Status UseKey(string pem) => Status.MissingRights;

        public override Status UsePrompt(Endpoint console) => Status.NotImplemented;

        public override Status BeginDeploy(ulong length) => Status.NotImplemented;

        public override Status DeployPart(ReadOnlySpan<byte> data) => Status.NotImplemented;

        public override Status EndDeploy(out string name, out string version, out string problem)
        {
            name = version = problem = "";
            return Status.NotImplemented;
        }
    }
}
