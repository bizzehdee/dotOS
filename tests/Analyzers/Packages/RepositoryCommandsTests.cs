using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.ShellSubsystem;
using DotOS.Subsystems;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>The shell's commands for repositories (#92) over a Package subsystem that only answers: what is fetched, what is installed, and what is said.</summary>
public sealed class RepositoryCommandsTests
{
    private const string First = "https://first.example/";
    private const string Second = "https://second.example/";

    private readonly FakePackages _packages = new();
    private readonly List<string> _lines = [];
    private readonly List<string> _fetched = [];
    private readonly HashSet<string> _missing = [];
    private readonly FakeTime _time = new();
    private int _files;                 // that were fetched and are still there
    private int _open;

    [Fact]
    public void UpdateGetsWhatIsNewerFromEach()
    {
        Offer();
        Assert.Equal(["updated greeter from 1.0.0 to 1.1.0", "updated battery from 0.1.0 to 0.2.0; drv reload battery puts it to use"], Run("update"));
        Assert.Equal([$"{First}index save 262144", $"{First}greeter-1.1.0.dkpkg save 100", $"{Second}index save 262144", $"{Second}battery-0.2.0.dkpkg save 300"], _fetched);
        Assert.Equal([$"{First} 1800000000", $"{Second} 1800000000"], _packages.Used);
        Assert.Equal((0, 0), (_files, _open));
        _fetched.Clear();
        Assert.Equal(["everything is up to date"], Run("update"));
        Assert.Equal([$"{First}index save 262144", $"{Second}index save 262144"], _fetched);
    }

    [Fact]
    public void WhatFailsDoesNotKeepTheRestBack()
    {
        Offer();
        _missing.Add(First + "greeter-1.1.0.dkpkg");
        Assert.Equal(["updated battery from 0.1.0 to 0.2.0; drv reload battery puts it to use", "1 could not be updated"], Run("update"));
        _packages.Problem = "it is not the package that the repository's index has";
        Offer();
        _missing.Clear();
        Assert.Equal(["greeter 1.1.0 was not installed: " + _packages.Problem, "battery 0.2.0 was not installed: " + _packages.Problem, "2 could not be updated"], Run("update"));
        Assert.Equal((0, 0), (_files, _open));
        // An index that cannot be had or is refused: nothing is said to be up to date.
        _missing.Add(First + "index");
        _packages.Refused = Second;
        Assert.Equal([$"{Second} is not used: its index has expired"], Run("update"));
        Assert.Equal((0, 0), (_files, _open));
    }

    [Fact]
    public void InstallTakesTheFirstThatHasIt()
    {
        Offer();
        Assert.Equal(["installed clock 2.0.0 from two"], Run("install", "clock"));
        Assert.Equal(["clock 2.0.0 is installed already"], Run("install", "clock"));
        Assert.Equal(["pci 0.1.0 is part of the system"], Run("install", "pci"));
        Assert.StartsWith("no repository has nothing;", Assert.Single(Run("install", "nothing")));
    }

    [Fact]
    public void AvailableShowsAllOfThem()
    {
        Offer();
        Assert.Equal(["greeter 1.1.0, in one; 1.0.0 is installed, and pkg update gets this one", "clock 2.0.0, in two", "battery 0.2.0, a driver, in two; 0.1.0 is installed, and pkg update gets this one",
            "pci 9.0.0, a driver, in two; 0.1.0 is part of the system"], Run("available"));
        _time.Status = Status.WouldBlock;
        Run("available");
        Assert.EndsWith(" 0", _packages.Used[^1]);
    }

    [Fact]
    public void RepositoriesAreAddedListedAndRemoved()
    {
        foreach (var command in new[] { "update", "available" })
            Assert.Equal(["there is no repository; pkg repo add <address> adds one"], Run(command));
        Assert.Empty(_fetched);
        Assert.Equal(["there is no repository"], Run("repo", "list"));
        Assert.Equal([$"added {First}; pkg available shows what it has"], Run("repo", "add", First));
        Assert.Equal([$"{First} is there already"], Run("repo", "add", First));
        Assert.StartsWith("an address", Assert.Single(Run("repo", "add", "http://x")));
        Assert.Equal([First + " one"], Run("repo", "list"));
        Assert.StartsWith("removed", Assert.Single(Run("repo", "remove", First)));
        Assert.StartsWith("there is no such", Assert.Single(Run("repo", "remove", First)));
        foreach (string[] words in new string[][] { ["repo"], ["repo", "add"], ["repo", "list", "x"], ["repo", "x", "y"] })
            Assert.StartsWith("usage: pkg repo", Assert.Single(Run(words)));
        _packages.Broken = true;
        Assert.Equal(["the list of repositories cannot be read from the system disk"], Run("repo", "list"));
        Assert.Equal(["the list of repositories cannot be read from the system disk"], Run("update"));
    }

    private void Offer()
    {
        _packages.Known.Clear();
        _packages.Known.AddRange([First, Second]);
        _packages.Offers[First] = [new("greeter", "1.1.0", false, 100, "1.0.0", PackageStanding.Newer)];
        _packages.Offers[Second] =
        [
            new("clock", "2.0.0", false, 200, "", PackageStanding.New), new("battery", "0.2.0", true, 300, "0.1.0", PackageStanding.Newer),
            new("pci", "9.0.0", true, 400, "0.1.0", PackageStanding.PartOfSystem),
        ];
    }

    private List<string> Run(params string[] words)
    {
        _lines.Clear();
        var repositories = new RepositoryCommands(_packages, new Repositories(_packages, _time, Fetch, "/Data/fetch/fetched", Open, _ => _open--, _ => _files--, _lines.Add), _lines.Add);
        new PackageCommands(_packages, Open, _ => _open--, (_, _) => Status.Ok, repositories, _lines.Add).Run(["pkg", .. words]);
        return [.. _lines];
    }

    private bool Fetch(string arguments)
    {
        _fetched.Add(arguments);
        if (_missing.Contains(arguments.Split(' ')[0]))
            return false;
        _files++;
        return true;
    }

    private Status Open(string path, out Endpoint file)
    {
        Assert.Equal("/Data/fetch/fetched", path);
        file = default;
        _open++;
        return Status.Ok;
    }

    private sealed record Offered(string Name, string Version, bool IsDriver, ulong Length, string Installed, PackageStanding Standing);

    private sealed class FakeTime : ITime
    {
        public Status Status { get; set; }

        public Status Monotonic(out ulong nanoseconds) => throw new NotSupportedException();

        public Status UtcNow(out ulong unixNanoseconds)
        {
            unixNanoseconds = 1_800_000_000UL * 1_000_000_000;
            return Status;
        }

        public Status SetUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status SeedUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status Source(out UtcSource source) => throw new NotSupportedException();
    }

    private sealed class FakePackages : PlayedPackages
    {
        private string _inUse = "";

        public List<string> Known { get; } = [];

        public Dictionary<string, List<Offered>> Offers { get; } = [];

        public List<string> Used { get; } = [];

        public string Problem { get; set; } = "";

        public string Refused { get; set; } = "";

        public bool Broken { get; set; }

        public override Status RepositoryAt(uint index, out string address, out string name)
        {
            address = index < Known.Count ? Known[(int)index] : "";
            name = NameOf(address);
            return Broken ? Status.DeviceError : address.Length != 0 ? Status.Ok : Status.NotFound;
        }

        public override Status AddRepository(string address, out string added)
        {
            added = address;
            if (!address.StartsWith("https://", StringComparison.Ordinal))
                return Status.InvalidArgument;
            if (Known.Contains(address))
                return Status.AlreadyExists;
            Known.Add(address);
            return Status.Ok;
        }

        public override Status RemoveRepository(string address) => Known.Remove(address) ? Status.Ok : Status.NotFound;

        public override Status UseIndex(string address, Endpoint file, ulong unixSeconds, out string name, out string problem)
        {
            Used.Add(address + " " + unixSeconds);
            _inUse = address;
            name = NameOf(address);
            problem = address == Refused ? "its index has expired" : "";
            return address == Refused ? Status.TimedOut : Status.Ok;
        }

        public override Status OfferedAt(uint index, out bool isDriver, out string name, out string version, out string file, out ulong length, out string installed, out PackageStanding standing)
        {
            var offers = Offers[_inUse];
            var offer = index < offers.Count ? offers[(int)index] : new Offered("", "", false, 0, "", default);
            (name, version, isDriver, length, installed, standing) = offer;
            file = $"{name}-{version}.dkpkg";
            return index < offers.Count ? Status.Ok : Status.NotFound;
        }

        public override Status InstallOffered(bool isDriver, string name, string version, Endpoint file, out string problem)
        {
            problem = Problem;
            if (problem.Length != 0)
                return Status.InvalidArgument;
            var offers = Offers[_inUse];
            var at = offers.FindIndex(each => each.Name == name && each.Version == version && each.IsDriver == isDriver);
            offers[at] = offers[at] with { Installed = version, Standing = PackageStanding.NotNewer };
            return Status.Ok;
        }

        private static string NameOf(string address) => address == First ? "one" : address == Second ? "two" : "";
    }
}
