using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.SoftwareSubsystem;
using DotOS.Subsystems;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>What Software (#98) lists and does, over a Package subsystem that only keeps lists: installed apps, two repositories, and what goes wrong.</summary>
public sealed class SoftwareTests
{
    private const string First = "https://first.example/";
    private const string Second = "https://second.example/";

    private readonly Store _store = new();
    private readonly List<string> _said = [];
    private readonly List<string> _fetched = [];
    private readonly HashSet<string> _missing = [];
    private readonly Catalogue _catalogue;

    public SoftwareTests()
    {
        var repositories = new Repositories(_store, new Clock(), Fetch, "fetched", Open, _ => { }, _ => { }, _said.Add);
        _catalogue = new Catalogue(_store, repositories, _said);
        _store.Installed["notes"] = ("1.0.0", "");
        _store.Installed["clock"] = ("2.0.0", "1.9.0");
    }

    [Fact]
    public void ItListsWhatIsThereAndWhatCouldBe()
    {
        Assert.Equal("", _catalogue.Refresh());
        Assert.Equal(["clock  2.0.0", "notes  1.0.0"], Lines());
        Assert.StartsWith("There is no repository yet.", _catalogue.Look());

        Offer();
        Assert.Equal("There are 2 updates.", _catalogue.Look());
        // The first repository that has something counts. What is part of the system cannot be replaced, and is not shown.
        Assert.Equal(["battery (driver)  0.1.0  -  0.2.0 is newer", "clock  2.0.0", "maps  3.0.0  -  not installed", "notes  1.0.0  -  1.1.0 is newer"], Lines());
        Assert.Equal([First, Second], _catalogue.Addresses);
    }

    [Fact]
    public void ItInstallsFromTheRepositoryThatHasIt()
    {
        Offer();
        _catalogue.Look();
        _fetched.Clear();
        // The second repository's index was the last that Package took, and this is the first one's.
        Assert.Equal("notes 1.1.0 is installed.", _catalogue.Install(Entry("notes")));
        Assert.Equal([First + "index", First + "notes-1.1.0.dkpkg"], _fetched);
        Assert.Equal("maps 3.0.0 is installed.", _catalogue.Install(Entry("maps")));
        Assert.EndsWith("It is used after a restart.", _catalogue.Install(Entry("battery")));
        Assert.Equal(["clock  2.0.0", "maps  3.0.0", "notes  1.1.0"], Lines());
        // The other repository has a still newer one, as pkg update would find.
        Assert.Equal("There is one update.", _catalogue.Look());
        Assert.Equal((Second, "1.2.0"), (Entry("notes").Address, Entry("notes").Available));

        Assert.Equal("notes is 1.0.0 again.", _catalogue.Rollback(Entry("notes")));
        Assert.Equal("1.1.0", Entry("notes").Previous);
        Assert.Equal("There is no version of maps before this one.", _catalogue.Rollback(Entry("maps")));
        Assert.Equal("maps is removed. Its data is still in /Data/maps.", _catalogue.Remove(Entry("maps"), false));
        Assert.Equal("notes and its data are removed.", _catalogue.Remove(Entry("notes"), true));
        Assert.Equal([("maps", false), ("notes", true)], _store.Removed);
        Assert.Equal(["clock  2.0.0", "notes  1.2.0  -  not installed"], Lines());
    }

    [Fact]
    public void WhatFailsIsSaidAndChangesNothing()
    {
        Offer();
        _missing.Add(First + "index");
        Assert.Equal("A repository could not be reached.", _catalogue.Look());
        Assert.DoesNotContain(_catalogue.Entries, each => each.Available == "1.1.0");
        _missing.Clear();
        _catalogue.Look();
        _missing.Add(First + "notes-1.1.0.dkpkg");
        Assert.Equal("notes could not be fetched.", _catalogue.Install(Entry("notes")));
        _missing.Clear();
        _store.Problem = "it is not the package that the repository's index has";
        Assert.Equal("notes 1.1.0 was not installed: " + _store.Problem, _catalogue.Install(Entry("notes")));
        // It can be tried again.
        Assert.Equal("1.1.0", Entry("notes").Available);
        _store.Problem = "";
        _store.Offers[First].Clear();
        Assert.StartsWith("The repository does not have it any more.", _catalogue.Install(Entry("notes")));
        Assert.Equal("1.0.0", Entry("notes").Installed);
        Assert.Contains("could not be removed", _catalogue.Remove(new Entry("nothing", false), false));
    }

    [Fact]
    public void RepositoriesComeAndGo()
    {
        Assert.StartsWith(First + " is added.", _catalogue.AddRepository(" " + First + " "));
        Assert.Equal(First + " is there already.", _catalogue.AddRepository(First));
        Assert.StartsWith("An address of a repository", _catalogue.AddRepository("http://x"));
        Offer();
        _catalogue.Look();
        Assert.StartsWith("It is removed.", _catalogue.RemoveRepository(Second));
        Assert.Equal([First], _catalogue.Addresses);
        // What only that one had cannot be installed any more.
        Assert.DoesNotContain(_catalogue.Entries, each => each.Name is "maps" or "battery");
        Assert.Contains("could not be removed", _catalogue.RemoveRepository(Second));
    }

    private Entry Entry(string name) => _catalogue.Entries.Single(each => each.Name == name);

    private string[] Lines() => [.. _catalogue.Entries.Select(each => each.Line)];

    private void Offer()
    {
        _store.Known.Clear();
        _store.Known.AddRange([First, Second]);
        _store.Offers[First] = [new("notes", "1.1.0", false), new("clock", "2.0.0", false)];
        _store.Offers[Second] = [new("maps", "3.0.0", false), new("notes", "1.2.0", false), new("battery", "0.2.0", true), new("pci", "9.0.0", true)];
    }

    private bool Fetch(string arguments)
    {
        var address = arguments.Split(' ')[0];
        _fetched.Add(address);
        return !_missing.Contains(address);
    }

    private static Status Open(string path, out Endpoint file)
    {
        file = default;
        return path == "fetched" ? Status.Ok : Status.NotFound;
    }

    private sealed record Offered(string Name, string Version, bool IsDriver);

    private sealed class Clock : ITime
    {
        public Status Monotonic(out ulong nanoseconds) => throw new NotSupportedException();

        public Status UtcNow(out ulong unixNanoseconds)
        {
            unixNanoseconds = 1_800_000_000UL * 1_000_000_000;
            return Status.Ok;
        }

        public Status SetUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status SeedUtc(ulong unixNanoseconds) => throw new NotSupportedException();

        public Status Source(out UtcSource source) => throw new NotSupportedException();
    }

    private sealed class Store : PlayedPackages
    {
        private readonly Dictionary<string, string> _drivers = new() { ["battery"] = "0.1.0" };
        private string _inUse = "";

        public SortedDictionary<string, (string Version, string Previous)> Installed { get; } = new(StringComparer.Ordinal);

        public List<string> Known { get; } = [];

        public Dictionary<string, List<Offered>> Offers { get; } = [];

        public List<(string, bool)> Removed { get; } = [];

        public string Problem { get; set; } = "";

        public override Status At(uint index, out string name, out string version, out string previous)
        {
            name = version = previous = "";
            if (index >= Installed.Count)
                return Status.NotFound;
            (name, (version, previous)) = Installed.ElementAt((int)index);
            return Status.Ok;
        }

        public override Status Rollback(string name, out string version)
        {
            version = "";
            if (!Installed.TryGetValue(name, out var app) || app.Previous.Length == 0)
                return Status.NotFound;
            version = app.Previous;
            Installed[name] = (app.Previous, app.Version);
            return Status.Ok;
        }

        public override Status Uninstall(string name, bool withData)
        {
            if (!Installed.Remove(name))
                return Status.NotFound;
            Removed.Add((name, withData));
            return Status.Ok;
        }

        public override Status RepositoryAt(uint index, out string address, out string name)
        {
            name = "";
            address = index < Known.Count ? Known[(int)index] : "";
            return address.Length != 0 ? Status.Ok : Status.NotFound;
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
            name = problem = "";
            _inUse = address;
            return Status.Ok;
        }

        public override Status OfferedAt(uint index, out bool isDriver, out string name, out string version, out string file, out ulong length, out string installed, out PackageStanding standing)
        {
            isDriver = false;
            name = version = file = installed = "";
            length = 100;
            standing = default;
            var offers = Offers[_inUse];
            if (index >= offers.Count)
                return Status.NotFound;
            (name, version, isDriver) = offers[(int)index];
            file = $"{name}-{version}.dkpkg";
            installed = isDriver ? _drivers.GetValueOrDefault(name, "") : Installed.GetValueOrDefault(name).Version ?? "";
            standing = name == "pci" ? PackageStanding.PartOfSystem : installed.Length == 0 ? PackageStanding.New
                : string.CompareOrdinal(version, installed) > 0 ? PackageStanding.Newer : PackageStanding.NotNewer;
            return Status.Ok;
        }

        public override Status InstallOffered(bool isDriver, string name, string version, Endpoint file, out string problem)
        {
            problem = Problem;
            if (problem.Length != 0 || !Offers[_inUse].Contains(new Offered(name, version, isDriver)))
                return Status.InvalidArgument;
            if (isDriver)
                _drivers[name] = version;
            else
                Installed[name] = (version, Installed.GetValueOrDefault(name).Version ?? "");
            return Status.Ok;
        }
    }
}
