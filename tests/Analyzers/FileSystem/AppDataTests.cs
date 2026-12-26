using DotKernel.Abi;
using DotKernel.FileSystemSubsystem;
using DotKernel.Interfaces;
using DotKernel.Tests.Analyzers.Block;
using DotKernel.Tests.TestFileSystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>FileSystem as ApiNative has it (#74): <c>/Data</c>, and through it a directory for each app.</summary>
[Collection(BlockCollection.Name)]
public sealed class AppDataTests
{
    private const FileRights ReadWrite = FileRights.Read | FileRights.Write;
    private readonly FileSystemHarness _files = new();
    private readonly MemoryTree _tree = new(100_000);
    private readonly OpenedDirectory _data;

    public AppDataTests() => _data = _files.Directory(ServiceRoles.AppData);

    [Fact]
    public void TheBadgeIsDataAndNothingElse()
    {
        Assert.Equal(Status.NotFound, _data.Stat("", out _));       // no system volume yet
        Assert.Equal(Status.NotFound, _data.MakeDirectory("app"));
        Mount();
        Assert.Equal(Status.Ok, _data.Stat("", out var top));
        Assert.True(top.IsDirectory);
        Assert.Equal(Status.Ok, _data.MakeDirectory("app"));
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.Admin).Stat("/Data/app", out _));
        foreach (var path in new[] { "../Home", "/../Home", "/Home", "Home", "/System", "/Volumes", "Data", "/Data/app" })
            Assert.NotEqual(Status.Ok, _data.Stat(path, out _));
        Assert.Equal(Status.MissingRights, _data.Remove(""));
        Assert.Equal(Status.Ok, _data.Remove("app"));
        foreach (var path in new[] { "", "/", "." })
        {
            // Also when it is empty.
            Assert.Equal(Status.MissingRights, _data.Remove(path));
            Assert.Equal(Status.MissingRights, _data.Rename(path, "x"));
            Assert.Equal(Status.AlreadyExists, _data.MakeDirectory(path));
        }

        Assert.Equal(Status.Ok, _data.Flush());
        Assert.Equal(Status.MissingRights, _files.WithBadge(ServiceRoles.AppData).NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void AnAppCannotLeaveItsDirectory()
    {
        Mount();
        var one = App("one");
        var other = App("other");
        Assert.Equal(Status.Ok, other.OpenFile("secret", ReadWrite, FileCreation.Always, out _));
        foreach (var path in new[] { "../other/secret", "/../other/secret", "other/secret", "/other/secret", "/Data/other/secret", "..", "x/../../other" })
        {
            Assert.NotEqual(Status.Ok, one.OpenFile(path, FileRights.Read, FileCreation.Never, out _));
            Assert.NotEqual(Status.Ok, one.Stat(path, out _));
            Assert.NotEqual(Status.Ok, one.Remove(path));
        }

        Assert.Equal(Status.MissingRights, new FileSystemProxy(one.Session).NextVolume(0, out _, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void AnAppUsesUpOnlyItsOwnSessions()
    {
        Mount();
        var greedy = App("greedy");
        for (var i = 0; i < SessionTable.MaxForApp; i++)
            Assert.Equal(i < SessionTable.MaxForApp - 1 ? Status.Ok : Status.QuotaExceeded, greedy.OpenFile("f", ReadWrite, FileCreation.IfMissing, out _));
        // Also through a directory of its own.
        Assert.Equal(Status.QuotaExceeded, greedy.OpenDirectory("", FileRights.Read, out _));
        var other = App("other");
        Assert.Equal(Status.Ok, other.OpenFile("f", ReadWrite, FileCreation.IfMissing, out _));
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.Admin).OpenFile("/Data/greedy/f", FileRights.Read, FileCreation.Never, out _));

        // As many greedy ones as ApiNative can run leave an admin its share.
        for (var app = 2; app < 16; app++)
        {
            var next = App("app" + app);
            while (next.OpenFile("f", ReadWrite, FileCreation.IfMissing, out _) == Status.Ok)
            {
            }
        }

        for (var i = 1; i < SessionTable.MaxForHolder; i++)
            Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.Admin).OpenFile("/Data/greedy/f", FileRights.Read, FileCreation.Never, out _));
    }

    [Fact]
    public void WhatAnAppHasOpenEndsWithIt()
    {
        Mount();
        var one = App("one");
        var other = App("other");
        Assert.Equal(Status.Ok, one.OpenFile("f", ReadWrite, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, other.OpenFile("f", ReadWrite, FileCreation.Always, out var others));
        one.Close();
        Assert.Equal(Status.PeerDied, file.Length(out _));
        Assert.Equal(Status.Ok, others.Length(out _));

        // All of them, for a new ApiNative; an admin's stay.
        Assert.Equal(Status.Ok, _files.Directory(ServiceRoles.Admin).OpenDirectory("/Data", FileRights.Read, out var admins));
        Assert.Equal(Status.Ok, _files.WithBadge(ServiceRoles.AppData).Close());
        Assert.Equal(Status.PeerDied, others.Length(out _));
        Assert.Equal(Status.Ok, admins.Stat("other/f", out _));
        Assert.Equal(1, _files.Sessions.Count);
        admins.Close();
        Assert.Equal((0, 0), (_files.Sessions.Count, _tree.Held));
        Assert.Equal(Status.Ok, _data.Stat("", out _));
    }

    [Fact]
    public void ASessionsBadgeNeverCountsAsARole()
    {
        // The clock's bits are where the roles are.
        Assert.False(SessionTable.IsAdmin((1UL << 63) | ServiceRoles.Admin));
        Assert.False(SessionTable.IsAdmin(ServiceRoles.AppData));
        Assert.True(SessionTable.IsAdmin(ServiceRoles.Admin | 5));
    }

    private void Mount() => Assert.Equal(Status.Ok, SystemLayout.Make(_files.Mount(_tree), 1));

    private OpenedDirectory App(string name)
    {
        Assert.Equal(Status.Ok, _data.MakeDirectory(name));
        Assert.Equal(Status.Ok, _data.OpenDirectory(name, ReadWrite, out var directory));
        return directory;
    }
}
