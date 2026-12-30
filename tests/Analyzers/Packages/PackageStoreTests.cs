using System.Text;
using DotOS.Abi;
using DotOS.Crypto;
using DotOS.Interfaces;
using DotOS.PackageSubsystem;
using DotOS.Subsystems;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.Persistence;
using DotOS.Tools.Sign;
using Xunit;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>Installing, updating, rolling back and removing (#78), through the FileSystem subsystem over memory; and a loss of power at every change.</summary>
[Collection(BlockCollection.Name)]
public sealed class PackageStoreTests : IDisposable
{
    private const string Name = "greeter";

    private readonly string _keys = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"store-keys-{Guid.NewGuid():N}")).FullName;
    private readonly P384PublicKey _key;
    private readonly PersistenceHarness _disk = new(ServiceRoles.AppFiles);

    public PackageStoreTests()
    {
        Signer.EnsureKey(_keys);
        _key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(_keys, Signer.PublicKeyFile)))!;
    }

    public void Dispose() => Directory.Delete(_keys, recursive: true);

    [Fact]
    public void AnAppIsInstalledUpdatedRolledBackAndRemoved()
    {
        var store = Boot();
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.0.0")));
        Assert.Equal(("1.0.0", "", "program 1.0.0"), State(store));
        // Only this architecture's files, and those for all.
        Assert.Equal("words of 1.0.0", Encoding.ASCII.GetString(_disk.Read("greeter/000001/files/resources/deep/words.txt")));
        Assert.Equal(Status.NotFound, _disk.All.Stat("/Apps/greeter/000001/files/arm64.txt", out _));

        Assert.Equal((Status.AlreadyExists, "1.0.0 is installed"), Install(store, Pack("1.0.0")));
        Assert.Equal((Status.AlreadyExists, "1.0.0 is installed"), Install(store, Pack("0.9.9")));
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.1.0")));
        Assert.Equal(("1.1.0", "1.0.0", "program 1.1.0"), State(store));
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.2.0")));
        Assert.Equal(("1.2.0", "1.1.0", "program 1.2.0"), State(store));
        Assert.Equal(["000002", "000003"], Versions());

        Assert.Equal(Status.Ok, store.Rollback(Name, out var version));
        Assert.Equal("1.1.0", version.ToString());
        Assert.Equal(("1.1.0", "1.2.0", "program 1.1.0"), State(store));
        Assert.Equal(("1.1.0", "1.2.0", "program 1.1.0"), State(Boot()));

        Assert.Equal(Status.Ok, _disk.All.MakeDirectory("/Data/greeter"));
        Assert.Equal(Status.Ok, store.Uninstall(Name, withData: false));
        Assert.Empty(_disk.Names());
        Assert.Equal(Status.Ok, _disk.All.Stat("/Data/greeter", out _));
        Assert.Equal(Status.NotFound, store.Uninstall(Name, withData: true));
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.0.0")));
        Assert.Equal(Status.Ok, store.Uninstall(Name, withData: true));
        Assert.Equal(Status.NotFound, _disk.All.Stat("/Data/greeter", out _));
        Assert.Equal(Status.NotFound, store.At(0, out _));
        Assert.Equal(Status.NotFound, store.Rollback(Name, out _));
        Assert.Equal(Status.NotFound, store.Program(Name, (_, _) => Status.Ok));
    }

    [Fact]
    public void TheProgramIsCalledWhatTheAppIs()
    {
        var store = Boot();
        foreach (var called in new[] { "program.tar", "other", "greeter.elf", "bin/greeter" })
        {
            PackagedFile[] files = [new("x64", called, [1, 2, 3]), new("any", "resources/words.txt", [4])];
            Assert.Equal((Status.NotImplemented, "it has no program called greeter for x64"), Install(store, Packager.Pack("App", Name, "1.0.0", files, _keys)));
        }

        // One for every architecture is none.
        Assert.Equal(Status.NotImplemented, Install(store, Packager.Pack("App", Name, "1.0.0", [new("any", Name, [1])], _keys)).Item1);
        Assert.Empty(_disk.Names());
    }

    [Fact]
    public void NoAppTakesTheNameOfAProgramOfTheSystem()
    {
        var store = Boot();
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.0.0")));
        store.Reserve(["ls", Name, ""]);
        Assert.Equal((Status.AlreadyExists, "the system has a program called greeter"), Install(store, Pack("1.1.0")));
        Assert.Equal((Status.AlreadyExists, "the system has a program called greeter"), Install(store, Pack("1.1.0"), anyVersion: true));
        // One from before stays, and can be removed.
        Assert.Equal(("1.0.0", "", "program 1.0.0"), State(store));
        Assert.Equal(Status.Ok, store.Uninstall(Name, withData: true));
    }

    [Fact]
    public void ADeveloperMayPutAnyVersionThere()
    {
        var store = Boot();
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.1.0"), anyVersion: true));
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.1.0"), anyVersion: true));
        Assert.Equal(("1.1.0", "1.1.0", "program 1.1.0"), State(store));
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.0.0"), anyVersion: true));
        Assert.Equal(("1.0.0", "1.1.0", "program 1.0.0"), State(Boot()));
        Assert.Equal(["000002", "000003"], Versions());
        var others = Directory.CreateDirectory(Path.Combine(_keys, "others")).FullName;
        Signer.EnsureKey(others);
        Assert.Equal((Status.MissingRights, "it is signed with another key"),
            Install(store, Packager.Pack("App", Name, "2.0.0", Files("2.0.0", "x64"), others), anyVersion: true));
    }

    [Fact]
    public void WhatIsNotForThisSystemIsRefusedAndLeavesNothing()
    {
        var store = Boot();
        Assert.Equal(Status.NotImplemented, Install(store, Pack("1.0.0", architecture: "arm64")).Status);
        Assert.Equal(Status.NotImplemented, Install(store, Pack("1.0.0", kind: "Driver")).Status);
        Assert.Equal(Status.InvalidArgument, Install(store, []).Status);
        Assert.Equal(Status.InvalidArgument, Install(store, "not a package at all"u8.ToArray()).Status);
        Assert.Equal(Status.InvalidArgument, Install(store, [.. Pack("1.0.0"), 0]).Status);
        var others = Directory.CreateDirectory(Path.Combine(_keys, "others")).FullName;
        Signer.EnsureKey(others);
        Assert.Equal((Status.MissingRights, "it is signed with another key"), Install(store, Packager.Pack("App", Name, "1.0.0", Files("1.0.0", "x64"), others)));
        Assert.Empty(_disk.Names());
    }

    [Fact]
    public void APackageChangedInAnyByteIsRefusedAndTheOldVersionStays()
    {
        var store = Boot();
        Assert.Equal(Status.Ok, Install(store, Pack("1.0.0")).Status);
        var package = Pack("2.0.0");
        var refused = 0;
        for (var i = 0; i < package.Length; i++)
        {
            var changed = (byte[])package.Clone();
            changed[i] ^= 0x01;
            // What is for another architecture is not looked at, and not installed.
            if (Install(store, changed).Status == Status.Ok)
            {
                Assert.InRange(i, package.AsSpan().IndexOf("program for arm64"u8), package.AsSpan().IndexOf("program for arm64"u8) + 16);
                Assert.Equal(Status.Ok, store.Uninstall(Name, withData: false));
                Assert.Equal(Status.Ok, Install(store, Pack("1.0.0")).Status);
                continue;
            }

            refused++;
            Assert.Equal(("1.0.0", "", "program 1.0.0"), State(store));
        }

        Assert.Equal(package.Length - "program for arm64".Length, refused);
        Assert.Single(Versions());
    }

    [Fact]
    public void ALossOfPowerLeavesTheOldOrTheNewVersionWhole()
    {
        // Each change from the same start, cut short at each write, and then a start that clears away what is left.
        Cut("install", _ => { }, store => Install(store, Pack("1.0.0")).Status, "", "1.0.0");
        Cut("update", store => Install(store, Pack("1.0.0")), store => Install(store, Pack("1.1.0")).Status, "1.0.0", "1.1.0");
        Cut("second update", store => { Install(store, Pack("1.0.0")); Install(store, Pack("1.1.0")); }, store => Install(store, Pack("1.2.0")).Status, "1.1.0", "1.2.0");
        Cut("rollback", store => { Install(store, Pack("1.0.0")); Install(store, Pack("1.1.0")); }, store => store.Rollback(Name, out _), "1.1.0", "1.0.0");
        Cut("uninstall", store => { Install(store, Pack("1.0.0")); Install(store, Pack("1.1.0")); }, store => store.Uninstall(Name, true), "1.1.0", "");
    }

    [Fact]
    public void ADamagedVersionGivesWayToTheOneBefore()
    {
        var store = Boot();
        Install(store, Pack("1.0.0"));
        Install(store, Pack("1.1.0"));
        var header = _disk.Read("greeter/000002/package");
        header[40] ^= 1;
        _disk.Write("greeter/000002/package", header);
        store = Boot();
        Assert.Equal(("1.0.0", "", "program 1.0.0"), State(store));
        Assert.Equal((Status.Ok, ""), Install(store, Pack("1.1.0")));
        Assert.Equal(("1.1.0", "1.0.0", "program 1.1.0"), State(Boot()));

        // A program that is not as long as it was signed is not handed out; one that was changed is for Process to refuse.
        _disk.Write("greeter/000002/files/greeter", [1]);
        Assert.Equal(Status.InvalidArgument, store.Program(Name, (_, _) => Status.Ok));
    }

    [Fact]
    public void ALossOfPowerWhileADamagedVersionIsReplacedLeavesAWholeOne()
    {
        // The new version may get the damaged one's number, which the choice on disk must not name any more by then.
        for (var cut = 0; ; cut++)
        {
            var store = Boot();
            Install(store, Pack("1.0.0"));
            Install(store, Pack("1.1.0"));
            _disk.Write("greeter/000002/package", [1]);
            store = Boot();
            _disk.Tree.Left = cut;
            store.At(0, out _);
            // A disk writes in any order, so a version that is not flushed yet must not be named, whatever is there of it.
            if (_disk.All.Stat("/Apps/greeter/000002", out _) == Status.NotFound)
                Assert.Equal((1, 0), Choice());
            var status = Install(store, Pack("1.2.0")).Status;
            _disk.Tree.Left = int.MaxValue;
            var after = Boot();
            var (version, _, program) = State(after);
            Assert.True(version == "1.2.0" || (status != Status.Ok && version == "1.0.0"), $"cut {cut}: {status}, but '{version}'");
            Assert.Equal("program " + version, program);
            Assert.Equal(Status.Ok, after.Uninstall(Name, true));
            if (status == Status.Ok)
                break;
            Assert.True(cut < 200);
        }
    }

    [Fact]
    public void AnyBytesInItsFilesAreSurvived()
    {
        var random = new Random(78);
        for (var round = 0; round < 60; round++)
        {
            var store = Boot();
            Install(store, Pack("1.0.0"));
            Install(store, Pack("1.1.0"));
            foreach (var file in (string[])["greeter/choice.a", "greeter/choice.b", "greeter/000001/package", "greeter/000002/package"])
            {
                if (random.Next(2) == 0)
                    continue;
                var bytes = new byte[random.Next(0, 300)];
                random.NextBytes(bytes);
                _disk.Write(file, bytes);
            }

            _disk.Write("stray", [1]);
            store = Boot();
            var version = State(store).Version;
            Assert.Contains(version, (string[])["", "1.0.0", "1.1.0"]);
            Assert.Equal(Status.Ok, Install(store, Pack("3.0.0")).Status);
            Assert.Equal("3.0.0", State(store).Version);
            Assert.Equal(Status.Ok, store.Uninstall(Name, true));
        }
    }

    private void Cut(string what, Action<PackageStore> before, Func<PackageStore, Status> change, string old, string next)
    {
        var seen = new HashSet<string>();
        for (var cut = 0; ; cut++)
        {
            var store = Boot();
            before(store);
            Assert.Equal(old, State(store).Version);
            _disk.Tree.Left = cut;
            var status = change(store);
            _disk.Tree.Left = int.MaxValue;
            var after = Boot();
            var (version, _, program) = State(after);
            Assert.True(version == next || (status != Status.Ok && version == old), $"{what}, cut {cut}: {status}, but '{version}'");
            Assert.Equal(version.Length == 0 ? "" : "program " + version, program);
            seen.Add(version);
            // Nothing is left over, and it can go on.
            Assert.True(version.Length == 0 ? _disk.Names().Count == 0 : Versions().Count <= 2, $"{what}, cut {cut}: {string.Join(' ', _disk.Names())}");
            Assert.Equal(Status.Ok, Install(after, Pack("9.0.0")).Status);
            Assert.Equal(Status.Ok, after.Uninstall(Name, true));
            Assert.Empty(_disk.Names());
            if (status == Status.Ok)
                break;
            Assert.True(cut < 200);
        }

        Assert.Equal(2, seen.Count);
    }

    private (int Current, int Previous) Choice()
    {
        byte[]? choice = null;
        Assert.Equal(Status.Ok, _disk.Work(apps =>
        {
            Assert.Equal(Status.Ok, apps.OpenDirectory(Name, FileRights.Read, out var own));
            var status = new TwoCopies("choice").Load(own, out choice, out _);
            own.Close();
            return status;
        }));
        Assert.True(InstalledApp.TryRead(choice!, out var current, out var previous));
        return (current, previous);
    }

    private PackageStore Boot() => new(_disk.With(ServiceRoles.AppFiles), _disk.With(ServiceRoles.AppData), _key, "x64");

    private (Status Status, string Problem) Install(PackageStore store, byte[] package, bool anyVersion = false)
    {
        var left = _disk.Tree.Left;
        _disk.Tree.Left = int.MaxValue;
        Assert.Equal(Status.Ok, _disk.All.OpenFile("/Home/it.dkpkg", FileRights.Read | FileRights.Write, FileCreation.IfMissing, out var file));
        file.SetLength(0);
        file.Write(package);
        _disk.Tree.Left = left;
        var status = store.Install(file, anyVersion, out _, out var problem);
        file.Close();
        return (status, problem);
    }

    private static (string Version, string Previous, string Program) State(PackageStore store)
    {
        var status = store.At(0, out var app);
        if (status == Status.NotFound)
            return ("", "", "");
        Assert.Equal(Status.Ok, status);
        var program = "";
        Assert.Equal(Status.Ok, store.Program(Name, (file, length) =>
        {
            var bytes = new byte[length];
            var result = file.Read(bytes, out _);
            program = Encoding.ASCII.GetString(bytes);
            return result;
        }));
        return (app!.Current!.Header.Version.ToString(), app.Previous?.Header.Version.ToString() ?? "", program);
    }

    private List<string> Versions()
    {
        var names = new List<string>();
        Assert.Equal(Status.Ok, _disk.All.OpenDirectory("/Apps/greeter", FileRights.Read, out var directory));
        ulong position = 0;
        while (directory.Next(ref position, out var entry) == Status.Ok)
        {
            if (entry.IsDirectory)
                names.Add(entry.Name);
        }

        directory.Close();
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private byte[] Pack(string version, string kind = "App", string architecture = "x64") => Packager.Pack(kind, Name, version, Files(version, architecture), _keys);

    private static PackagedFile[] Files(string version, string architecture) =>
    [
        new(architecture, Name, Encoding.ASCII.GetBytes("program " + version)), new("riscv64", "arm64.txt", "program for arm64"u8.ToArray()),
        new("any", "resources/deep/words.txt", Encoding.ASCII.GetBytes("words of " + version)),
    ];
}
