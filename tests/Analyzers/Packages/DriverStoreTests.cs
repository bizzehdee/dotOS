using System.Text;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.DeviceSubsystem;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.PackageSubsystem;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.Analyzers.Persistence;
using DotKernel.Tools.Sign;
using Xunit;

namespace DotKernel.Tests.Analyzers.Packages;

/// <summary>
/// Drivers on the disk (#80), as Package writes and Device reads them, through the FileSystem subsystem over memory; and a loss of power at every
/// change. Device's part, whether a driver is signed and fits, is a stand-in: a driver is good when its text begins with <c>good</c>, which half of it never does.
/// </summary>
[Collection(BlockCollection.Name)]
public sealed class DriverStoreTests : IDisposable
{
    private const string Name = "acpi-button";

    private readonly string _keys = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, $"driver-keys-{Guid.NewGuid():N}")).FullName;
    private readonly P384PublicKey _key;
    private readonly PersistenceHarness _disk = new(ServiceRoles.DriverFiles);
    private readonly FakeDevice _device = new();

    public DriverStoreTests()
    {
        Signer.EnsureKey(_keys);
        _key = P384PublicKey.FromPem(File.ReadAllText(Path.Combine(_keys, Signer.PublicKeyFile)))!;
    }

    public void Dispose() => Directory.Delete(_keys, recursive: true);

    [Fact]
    public void ADriverIsCheckedStoredAndUsed()
    {
        Assert.Equal((Status.Ok, ""), Install(Pack("good 1")));
        Assert.Equal(["check acpi-button newer: good 1", "use acpi-button later: good 1"], _device.Asked);
        Assert.Equal("good 1", Newest());
        Assert.Equal((Status.Ok, ""), Install(Pack("good 2"), isDeployed: true));
        Assert.Equal(["check acpi-button any: good 2", "use acpi-button now: good 2"], _device.Asked[2..]);
        Assert.Equal((Status.Ok, ""), Install(Pack("good 3")));
        Assert.Equal("good 3", Newest());
        // The one before stays.
        Assert.Equal(["000002.tar", "000003.tar"], Files());
    }

    [Fact]
    public void WhatIsRefusedNeverReachesTheDisk()
    {
        Assert.Equal((Status.InvalidArgument, "not good"), Install(Pack("bad")));
        Assert.Equal((Status.NotImplemented, "it has no driver for x64"), Install(Pack("good", architecture: "arm64")));
        Assert.Equal((Status.NotImplemented, "it has no driver for x64"), Install(Pack("good", architecture: "any")));
        Assert.Equal((Status.NotImplemented, "it has no driver for x64"), Install(Pack("")));
        var changed = Pack("good");
        changed[^1] ^= 1;
        Assert.Equal((Status.InvalidArgument, "program.tar is not the file that was signed"), Install(changed));
        Assert.Empty(_disk.Names());
        Assert.Equal(["check acpi-button newer: bad"], _device.Asked);
    }

    [Fact]
    public void TheHighestGoodNumberIsTheDriver()
    {
        Put("x64/000001.tar", "good 1");
        Put("x64/000007.tar", "good 7");
        Put("x64/000009.tar", "bad");
        Put("x64/000010.tar", "");
        Put("x64/11.tar", "good, but no number of ours");
        Put("x64/000012.txt", "good, but no archive");
        Put("arm64/000099.tar", "good for another machine");
        Assert.Equal("good 7", Newest());
        Assert.Equal(["acpi-button: good 7"], All());
        // The next is above them all.
        Assert.Equal((Status.Ok, ""), Install(Pack("good 11")));
        Assert.Equal("good 11", Newest());
        Assert.Contains("000011.tar", Files());
    }

    [Fact]
    public void WhatIsNoDriverIsLeftOut()
    {
        Put("x64/000001.tar", "good");
        _disk.Write("a file", [1]);
        Assert.Equal(Status.Ok, _disk.All.MakeDirectory(_disk.Root + "empty"));
        Assert.Equal(Status.Ok, _disk.All.MakeDirectory(_disk.Root + "Not One Of Ours"));
        Assert.Equal(["acpi-button: good"], All());
        Assert.Equal(Status.NotFound, Disk().Read("empty", (_, _, _) => null));
        Assert.Equal(Status.NotFound, Disk().Read("nothing", (_, _, _) => null));
        Assert.Equal(Status.NotFound, Disk().Read(Name, (_, _, _) => "no"));
    }

    [Fact]
    public void ALossOfPowerLeavesTheOldDriverOrTheNew()
    {
        var seen = new HashSet<string>();
        for (var cut = 0; ; cut++)
        {
            var disk = new PersistenceHarness(ServiceRoles.DriverFiles);
            Assert.Equal((Status.Ok, ""), Install(Pack("good 1"), disk: disk));
            // Another cut before it, so that a broken file is there already.
            disk.Tree.Left = 2;
            Install(Pack("good 2"), disk: disk);
            disk.Tree.Left = cut;
            var status = Install(Pack("good 3"), disk: disk).Status;
            disk.Tree.Left = int.MaxValue;
            var found = Newest(disk);
            Assert.True(found == "good 3" || (found == "good 1" && status != Status.Ok), $"cut {cut}: {status}, {found}");
            seen.Add(found);
            Assert.Equal((Status.Ok, ""), Install(Pack("good 4"), disk: disk));
            Assert.Equal("good 4", Newest(disk));
            if (status == Status.Ok && disk.Tree.Left == int.MaxValue && cut > 20)
                break;
        }

        Assert.Equal(["good 1", "good 3"], seen.Order());
    }

    /// <summary>Read by the names that a driver has in the initrd, whatever made the package.</summary>
    [Fact]
    public void TheToolPacksADriverAsTheInitrdHasIt()
    {
        var image = Path.Combine(_keys, "image");
        foreach (var (end, text) in new[] { ("", "the ELF"), (".manifest", "the manifest"), (".sig", "dotkernel-signature 1\nkind Driver\n") })
            File.WriteAllText(image + end, text);
        Assert.Equal("Driver", Packager.KindOf(image));
        var packed = Packager.Driver("x64", image, Name);
        Assert.Equal(("x64", "program.tar"), (packed.Architecture, packed.Path));
        using var reader = new System.Formats.Tar.TarReader(new MemoryStream(packed.Content));
        var names = new List<string>();
        while (reader.GetNextEntry() is { } entry)
            names.Add(entry.Name);
        Assert.Equal(["drivers/acpi-button/driver.elf", "drivers/acpi-button/driver.manifest", "drivers/acpi-button/driver.elf.sig"], names);
    }

    private byte[] Pack(string content, string architecture = "x64") =>
        Packager.Pack("Driver", Name, "1.0.0", [new PackagedFile(architecture, Packager.ProgramPath, Encoding.ASCII.GetBytes(content))], _keys);

    private (Status Status, string Problem) Install(byte[] package, bool isDeployed = false, PersistenceHarness? disk = null)
    {
        disk ??= _disk;
        var left = disk.Tree.Left;
        disk.Tree.Left = int.MaxValue;
        Assert.Equal(Status.Ok, disk.All.OpenFile("/Home/it.dkpkg", FileRights.Read | FileRights.Write, FileCreation.IfMissing, out var file));
        file.SetLength(0);
        file.Write(package);
        Assert.Equal(Status.Ok, PackageReader.Open(file, _key, out var header, out var contents, out var problem));
        disk.Tree.Left = left;
        var status = new DriverStore(disk.With(ServiceRoles.DriverFiles), _device, "x64").Install(file, header!, contents, isDeployed, out problem);
        file.Close();
        return (status, problem);
    }

    // As Device has it: only to read.
    private DriverDisk Disk(PersistenceHarness? disk = null) => new((disk ?? _disk).With(ServiceRoles.DriverFiles | ServiceRoles.FileReader), "x64");

    private string Newest(PersistenceHarness? disk = null)
    {
        var found = "";
        Assert.Equal(Status.Ok, Disk(disk).Read(Name, (_, file, length) => Take(file, length, text => found = text)));
        return found;
    }

    private List<string> All()
    {
        var found = new List<string>();
        Assert.Equal(Status.Ok, Disk().ReadAll((name, file, length) => Take(file, length, text => found.Add($"{name}: {text}"))));
        return found;
    }

    private static string? Take(OpenedFile file, int length, Action<string> taken)
    {
        var bytes = new byte[length];
        Assert.Equal(Status.Ok, file.Read(bytes, out _));
        var text = Encoding.ASCII.GetString(bytes);
        if (!text.StartsWith("good", StringComparison.Ordinal))
            return "not good";
        taken(text);
        return null;
    }

    private void Put(string path, string text)
    {
        foreach (var directory in new[] { Name, Name + "/x64", Name + "/arm64" })
            _disk.All.MakeDirectory(_disk.Root + directory);
        _disk.Write(Name + "/" + path, Encoding.ASCII.GetBytes(text));
    }

    private List<string> Files()
    {
        var names = new List<string>();
        Assert.Equal(Status.Ok, _disk.All.OpenDirectory($"{_disk.Root}{Name}/x64", FileRights.Read, out var directory));
        ulong position = 0;
        while (directory.Next(ref position, out var entry) == Status.Ok)
            names.Add(entry.Name);
        directory.Close();
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private sealed class FakeDevice : IDriverUser
    {
        public List<string> Asked { get; } = [];

        public Status Check(string name, MemoryObject archive, bool anyVersion, out string problem)
        {
            var text = Read(archive);
            Asked.Add($"check {name} {(anyVersion ? "any" : "newer")}: {text}");
            problem = text.StartsWith("good", StringComparison.Ordinal) ? "" : "not good";
            return problem.Length == 0 ? Status.Ok : Status.InvalidArgument;
        }

        public Status Use(string name, MemoryObject archive, bool reload, out string problem)
        {
            Asked.Add($"use {name} {(reload ? "now" : "later")}: {Read(archive)}");
            problem = "";
            return Status.Ok;
        }

        public Status Installed(string name, out string version, out bool isPartOfSystem) => throw new NotSupportedException();

        private static string Read(MemoryObject archive)
        {
            var pages = PageBuffer.Open(archive, out var status);
            Assert.Equal(Status.Ok, status);
            var bytes = new byte[pages.Length];
            Assert.Equal(Status.Ok, pages.Read(0, bytes));
            // The call moved it: whoever sent it has it no more.
            pages.Close();
            return Encoding.ASCII.GetString(bytes).TrimEnd('\0');
        }
    }
}
