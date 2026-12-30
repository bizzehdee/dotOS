using DotOS.Abi;
using DotOS.FileSystemSubsystem;
using DotOS.Interfaces;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.FileSystem;

/// <summary>Sessions to one name or two and nothing else (#228): who gets one, what it reaches, and when it ends. FileCommandTests has what the commands do with them.</summary>
[Collection(BlockCollection.Name)]
public sealed class NamedFilesTests
{
    private const FileRights All = FileRights.Read | FileRights.Write;

    private readonly FileSystemHarness _files = new();
    private readonly OpenedDirectory _shell;

    public NamedFilesTests()
    {
        Assert.Equal(Status.Ok, SystemLayout.Make(_files.Mount(new MemoryTree(1_000_000)), _files.Time));
        _files.Mount(new MemoryTree(1_000_000), "Volumes", "other");
        _shell = _files.Directory(ServiceRoles.FileEditor);
    }

    [Fact]
    public void OnlyARoleCanNameAndNoMoreThanItHas()
    {
        Assert.Equal(Status.MissingRights, _files.Directory(5).OpenNames("/Home/a", FileRights.Read, "", FileRights.None, out _));
        Assert.Equal(Status.MissingRights, _files.Directory(ServiceRoles.FileReader).OpenNames("/Home/a", FileRights.Write, "", FileRights.None, out _));
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.FileReader).OpenNames("/Home/a", FileRights.List, "", FileRights.None, out var read));
        read.Close();
        // An app, or a program that has names, cannot make others of them.
        Assert.Equal(Status.Ok, _shell.OpenDirectory("/Home", All, out var home));
        Assert.Equal(Status.MissingRights, home.OpenNames("a", FileRights.Read, "", FileRights.None, out _));
        Assert.Equal(Status.Ok, _shell.OpenNames("/Home/a", All, "/Home/b", All, out var names));
        Assert.Equal(Status.MissingRights, names.OpenNames("1", FileRights.Read, "", FileRights.None, out _));
        names.Close();
        home.Close();
        Assert.Equal(Status.InvalidArgument, _shell.OpenNames("/Home/a", FileRights.None, "", FileRights.None, out _));
        Assert.Equal(Status.InvalidArgument, _shell.OpenNames("/Home/a", (FileRights)8, "", FileRights.None, out _));
        Assert.Equal(0, _files.Sessions.Count);
    }

    [Fact]
    public void WhatIsNotThereYetCanBeMadeAndTheSystemsStaysTheSystems()
    {
        Assert.Equal(Status.Ok, _shell.OpenNames("/Home/new", FileRights.Write, "/System/new", FileRights.Write, out var names));
        Assert.Equal((Status.Ok, "/Home/new"), (names.NamedPath("1", out var path), path));
        Assert.Equal((Status.Ok, "/System/new"), (names.NamedPath("2", out path), path));
        Assert.Equal((Status.NotFound, ""), (names.NamedPath("3", out path), path));
        Assert.Equal(Status.NotFound, names.Stat("1", out _));
        Assert.Equal(Status.Ok, names.MakeDirectory("1"));
        Assert.True(names.Stat("1", out var entry) == Status.Ok && entry.IsDirectory);
        Assert.Equal(Status.InvalidArgument, names.MakeDirectory("1/below"));
        Assert.Equal(Status.MissingRights, names.MakeDirectory("2"));
        Assert.Equal(Status.MissingRights, names.Rename("1", "2"));
        Assert.Equal(Status.MissingRights, names.OpenFile("2", FileRights.Write, FileCreation.IfMissing, out _));
        Assert.Equal(Status.Ok, names.Flush());
        Assert.Equal(Status.Ok, names.Remove("1"));
        names.Close();
        Assert.Equal(Status.Ok, _shell.OpenNames("/Home/../System/x", FileRights.Read, "", FileRights.None, out names));
        Assert.Equal(Status.InvalidArgument, names.Stat("1", out _));
        names.Close();
        Assert.Equal((Status.NotFound, ""), (_shell.NamedPath("1", out path), path));
        // A volume's top, which is nobody's to remove.
        Assert.Equal(Status.Ok, _shell.OpenNames("/Volumes/other", FileRights.Write, "/Volumes", FileRights.Write, out names));
        Assert.Equal(Status.MissingRights, names.Remove("1"));
        Assert.Equal(Status.MissingRights, names.Remove("2"));
        names.Close();
    }

    [Fact]
    public void WhatWasOpenedThroughThemEndsWithThem()
    {
        Assert.Equal(Status.Ok, _shell.OpenNames("/Home/a", All, "", FileRights.None, out var names));
        Assert.Equal(Status.Ok, names.OpenFile("1", FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write("text"u8));
        Assert.Equal(2, _files.Sessions.Count);
        names.Close();
        Assert.Equal(Status.PeerDied, file.Write("more"u8));
        Assert.Equal(0, _files.Sessions.Count);
        file.Close();
        for (var i = 0; i < SessionTable.MaxForApp; i++)
            Assert.Equal(Status.Ok, _shell.OpenNames("/Home/a", All, "", FileRights.None, out _));
        Assert.Equal(Status.QuotaExceeded, _shell.OpenNames("/Home/a", All, "", FileRights.None, out _));
        _shell.Close();
        Assert.Equal(0, _files.Sessions.Count);
        _files.MintStatus = Status.QuotaExceeded;
        Assert.Equal(Status.QuotaExceeded, _files.Directory(ServiceRoles.FileEditor).OpenNames("/Home/a", All, "", FileRights.None, out _));
        Assert.Equal(0, _files.Sessions.Count);
    }
}
