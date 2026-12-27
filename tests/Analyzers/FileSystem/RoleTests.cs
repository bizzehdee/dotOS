using DotKernel.Abi;
using DotKernel.FileSystemSubsystem;
using DotKernel.Interfaces;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.TestFileSystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>What the capabilities that Init gives to subsystems reach (#78): one directory each, and for the shell everything, but only to read.</summary>
[Collection(BlockCollection.Name)]
public sealed class RoleTests
{
    private readonly FileSystemHarness _files = new();

    public RoleTests() => Assert.Equal(Status.Ok, SystemLayout.Make(_files.Mount(new MemoryTree(100_000)), _files.Time));

    [Theory]
    [InlineData(ServiceRoles.AppFiles, "/Apps")]
    [InlineData(ServiceRoles.LogFiles, "/System/Logs")]
    [InlineData(ServiceRoles.ConfigFiles, "/System/Config")]
    [InlineData(ServiceRoles.DriverFiles, "/System/Drivers")]
    public void ASubsystemHasItsDirectoryAndNoOther(ulong role, string path)
    {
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
}
