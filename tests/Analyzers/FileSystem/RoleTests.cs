using DotOS.Abi;
using DotOS.FileSystemSubsystem;
using DotOS.Interfaces;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.FileSystem;

/// <summary>What the capabilities that Init gives to subsystems reach (#78): one directory each, and for the shell everything, but only to read.</summary>
[Collection(BlockCollection.Name)]
public sealed class RoleTests
{
    private readonly FileSystemHarness _files = new();

    public RoleTests() => Assert.Equal(Status.Ok, SystemLayout.Make(_files.Mount(new MemoryTree(100_000)), _files.Time));

    [Theory]
    [InlineData(ServiceRoles.AppFiles, "/Apps")]
    [InlineData(ServiceRoles.Firmware, "/EFI")]
    [InlineData(ServiceRoles.LogFiles, "/System/Logs")]
    [InlineData(ServiceRoles.ConfigFiles, "/System/Config")]
    [InlineData(ServiceRoles.DriverFiles, "/System/Drivers")]
    public void ASubsystemHasItsDirectoryAndNoOther(ulong role, string path)
    {
        // Only the image brings this one.
        Assert.Equal(role == ServiceRoles.Firmware ? Status.Ok : Status.AlreadyExists, _files.Directory(ServiceRoles.Admin).MakeDirectory(path));
        var own = _files.Directory(role);
        Assert.Equal(Status.Ok, own.MakeDirectory("made here"));
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.Admin).Stat(path + "/made here", out _));
        foreach (var other in new[] { "..", "../Logs", "../../Home", "/Home", "/System", "Data", "/Data", path, "/Volumes" })
        {
            Assert.NotEqual(Status.Ok, own.Stat(other, out _));
            Assert.NotEqual(Status.Ok, own.OpenDirectory(other, FileRights.Read, out _));
        }

        Assert.Equal(Status.MissingRights, _files.WithBadge(role).NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
    }

    /// <summary>Device's (#80): one directory, and nothing in it can be changed.</summary>
    [Fact]
    public void ARoleWithTheReadersOnlyReads()
    {
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.DriverFiles).MakeDirectory("pci"));
        var own = _files.Directory(ServiceRoles.DriverFiles | ServiceRoles.FileReader);
        Assert.Equal(Status.Ok, own.Stat("pci", out _));
        Assert.NotEqual(Status.Ok, own.Stat("/Home", out _));
        Assert.Equal(Status.MissingRights, own.MakeDirectory("other"));
        Assert.Equal(Status.MissingRights, own.Remove("pci"));
        Assert.Equal(Status.MissingRights, own.OpenFile("it", FileRights.Write, FileCreation.IfMissing, out _));
    }

    [Fact]
    public void TheReaderSeesEverythingAndChangesNothing()
    {
        var admin = _files.Directory(ServiceRoles.Admin);
        Assert.Equal(Status.Ok, admin.OpenFile("/Home/it", FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write("text"u8));
        file.Close();
        var reader = _files.Directory(ServiceRoles.FileReader);
        Assert.Equal(Status.Ok, reader.OpenFile("/Home/it", FileRights.Read, FileCreation.Never, out var read));
        var bytes = new byte[10];
        Assert.Equal((Status.Ok, 4), (read.Read(bytes, out var count), count));
        Assert.Equal(Status.MissingRights, read.Write("other"u8));
        Assert.Equal(Status.MissingRights, read.SetLength(0));
        Assert.Equal(Status.MissingRights, reader.OpenFile("/Home/it", FileRights.Read | FileRights.Write, FileCreation.Never, out _));
        Assert.Equal(Status.MissingRights, reader.OpenFile("/Home/new", FileRights.Read, FileCreation.IfMissing, out _));
        Assert.Equal(Status.MissingRights, reader.OpenDirectory("/Home", FileRights.Write, out _));
        Assert.Equal(Status.MissingRights, reader.MakeDirectory("/Home/new"));
        Assert.Equal(Status.MissingRights, reader.Remove("/Home/it"));
        Assert.Equal(Status.MissingRights, reader.Rename("/Home/it", "/Home/other"));

        // Nor through a directory that it opened.
        Assert.Equal(Status.Ok, reader.OpenDirectory("/Home", FileRights.Read, out var home));
        Assert.Equal(Status.MissingRights, home.Remove("it"));
        Assert.Equal(Status.MissingRights, home.OpenFile("it", FileRights.Write, FileCreation.Never, out _));
        Assert.Equal(Status.Ok, admin.Stat("/Home/it", out var entry));
        Assert.Equal(4UL, entry.Length);
    }

    /// <summary>The shell's (#174): it changes anything but /System, /Apps and /EFI, however they are reached.</summary>
    [Fact]
    public void TheEditorChangesEverythingButTheSystemsOwn()
    {
        var files = new FileSystemHarness();
        Assert.Equal(Status.Ok, SystemLayout.Make(files.Mount(new AliasedTree()), files.Time));
        files.Mount(new MemoryTree(100_000), "Volumes", "other");
        var admin = files.Directory(ServiceRoles.Admin);
        Assert.Equal(Status.Ok, admin.MakeDirectory("/EFI"));
        foreach (var path in new[] { "/System/Config/it", "/Apps/it", "/EFI/it", "/Home/it" })
        {
            Assert.Equal(Status.Ok, admin.OpenFile(path, FileRights.Write, FileCreation.Always, out var made));
            Assert.Equal(Status.Ok, made.Write("text"u8));
            made.Close();
        }

        var editor = files.Directory(ServiceRoles.FileEditor);
        Assert.Equal(Status.Ok, editor.OpenDirectory("/", FileRights.Read | FileRights.Write, out var top));
        foreach (var from in new[] { editor, top })
        {
            foreach (var directory in new[] { "/System", "system", "/./SYSTEM", "SYSTEM~1", "/System/Config", "/SYSTEM~1/Config", "/Apps", "APPS~1", "//apps/.", "/EFI", "efi" })
            {
                Assert.Equal(Status.Ok, from.OpenDirectory(directory, FileRights.Read, out var reading));
                Assert.Equal(Status.MissingRights, reading.MakeDirectory("new"));
                Assert.Equal(Status.MissingRights, reading.OpenFile("new", FileRights.Write, FileCreation.IfMissing, out _));
                reading.Close();
                Assert.Equal(Status.MissingRights, from.OpenDirectory(directory, FileRights.Write, out _));
                Assert.Equal(Status.MissingRights, from.OpenDirectory(directory, FileRights.Read | FileRights.Write, out _));
                Assert.Equal(Status.MissingRights, from.Remove(directory));
                Assert.Equal(Status.MissingRights, from.Rename(directory, "/Home/taken"));
                Assert.Equal(Status.MissingRights, from.Exchange(directory, "/Home"));
                Assert.Equal(Status.MissingRights, from.Exchange("/Home", directory));
                Assert.Equal(Status.MissingRights, from.MakeDirectory(directory + "/new"));
                Assert.Equal(Status.MissingRights, from.Rename("/Home/it", directory + "/it2"));
                foreach (var creation in new[] { FileCreation.Never, FileCreation.IfMissing, FileCreation.Always })
                    Assert.Equal(Status.MissingRights, from.OpenFile(directory + "/it", FileRights.Write, creation, out _));
                Assert.Equal(Status.MissingRights, from.OpenFile(directory + "/new", FileRights.Read, FileCreation.IfMissing, out _));
            }

            Assert.Equal(Status.Ok, from.OpenFile("/System/Config/it", FileRights.Read, FileCreation.Never, out var file));
            Assert.Equal(Status.MissingRights, file.Write("other"u8));
            Assert.Equal(Status.MissingRights, file.SetLength(0));
            file.Close();

            Assert.Equal(Status.Ok, from.MakeDirectory("/new"));
            Assert.Equal(Status.Ok, from.Rename("/Home/it", "/new/it"));
            Assert.Equal(Status.Ok, from.OpenFile("/new/it", FileRights.Write, FileCreation.Never, out file));
            Assert.Equal(Status.Ok, file.Append("more"u8));
            file.Close();
            Assert.Equal(Status.Ok, from.Rename("/new/it", "/Home/it"));
            Assert.Equal(Status.Ok, from.Remove("/new"));
            // Another disk's directories of those names are its own.
            Assert.Equal(Status.Ok, from.MakeDirectory("/Volumes/other/System"));
            Assert.Equal(Status.Ok, from.MakeDirectory("/Volumes/other/System/Apps"));
            Assert.Equal(Status.Ok, from.Remove("/Volumes/other/System/Apps"));
            Assert.Equal(Status.Ok, from.Remove("/Volumes/other/System"));
        }

        Assert.Equal(Status.MissingRights, files.WithBadge(ServiceRoles.FileEditor).NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
    }

    /// <summary>For Picker (#186) the system's own directories and the apps' are not there, by no name and through no session.</summary>
    [Fact]
    public void WhoeverPicksDoesNotSeeTheSystemsOwn()
    {
        var files = new FileSystemHarness();
        files.Mount(new AliasedTree());
        files.Mount(new MemoryTree(100_000), "Volumes", "other");
        var admin = files.Directory(ServiceRoles.Admin);
        foreach (var path in new[] { "/System", "/System/Config", "/Apps", "/Data", "/Data/app", "/Home" })
            Assert.Equal(Status.Ok, admin.MakeDirectory(path));
        foreach (var path in new[] { "/System/Config/it", "/Apps/it", "/Data/app/it", "/Home/it" })
        {
            Assert.Equal(Status.Ok, admin.OpenFile(path, FileRights.Write, FileCreation.Always, out var made));
            made.Close();
        }

        var picker = files.Directory(ServiceRoles.PickedFiles);
        Assert.Equal(Status.Ok, picker.OpenDirectory("/", FileRights.Read | FileRights.Write, out var top));
        foreach (var from in new[] { picker, top })
        {
            var names = new List<string>();
            for (var position = 0UL; from.Next(ref position, out var entry) == Status.Ok;)
                names.Add(entry.Name);
            Assert.Equal(["Home", "Volumes"], names.Order());

            foreach (var directory in new[] { "/System", "system", "/./SYSTEM", "SYSTEM~1", "/System/Config", "/SYSTEM~1/Config", "/Apps", "APPS~1", "//apps/.", "/Data", "data/app" })
            {
                Assert.Equal(Status.NotFound, from.OpenDirectory(directory, FileRights.Read, out _));
                Assert.Equal(Status.NotFound, from.Stat(directory, out _));
                Assert.Equal(Status.NotFound, from.Remove(directory));
                Assert.Equal(Status.NotFound, from.Rename(directory, "/Home/taken"));
                Assert.Equal(Status.NotFound, from.Rename("/Home/it", directory + "/it2"));
                Assert.Equal(Status.NotFound, from.MakeDirectory(directory + "/new"));
                foreach (var creation in new[] { FileCreation.Never, FileCreation.IfMissing, FileCreation.Always })
                    Assert.Equal(Status.NotFound, from.OpenFile(directory + "/it", FileRights.Read | FileRights.Write, creation, out _));
            }

            Assert.Equal(Status.Ok, from.OpenFile("/Home/it", FileRights.Read, FileCreation.Never, out var file));
            Assert.Equal(Status.MissingRights, file.Write("no"u8));
            file.Close();
            Assert.Equal(Status.Ok, from.MakeDirectory("/Volumes/other/System"));
            Assert.Equal(Status.Ok, from.Remove("/Volumes/other/System"));
        }

        // What a folder that was picked for one app has open does not count for another's.
        Assert.Equal(Status.Ok, picker.OpenDirectory("/Home", FileRights.Read, out var folder));
        var status = Status.Ok;
        while (status == Status.Ok)
            status = folder.OpenFile("it", FileRights.Read, FileCreation.Never, out _);
        Assert.Equal(Status.QuotaExceeded, status);
        Assert.Equal(Status.Ok, picker.OpenFile("/Home/it", FileRights.Read, FileCreation.Never, out _));
    }

    /// <summary>One that is not there is not made either.</summary>
    [Fact]
    public void TheEditorDoesNotMakeTheSystemsOwn()
    {
        var files = new FileSystemHarness();
        files.Mount(new MemoryTree(100_000));
        var editor = files.Directory(ServiceRoles.FileEditor);
        Assert.Equal(Status.Ok, editor.MakeDirectory("mine"));
        Assert.Equal(Status.MissingRights, editor.MakeDirectory("System"));
        Assert.Equal(Status.MissingRights, editor.Rename("mine", "apps"));
    }

    /// <summary>With second names for two directories, as FAT gives them, and no difference between large and small letters.</summary>
    private sealed class AliasedTree() : MemoryTree(100_000)
    {
        public override Status Lookup(ulong directory, string name, out ulong node) => base.Lookup(directory, directory != IFileSystemDriver.RootNode ? name
            : name.ToUpperInvariant() switch { "SYSTEM~1" or "SYSTEM" => "System", "APPS~1" or "APPS" => "Apps", _ => name }, out node);
    }
}
