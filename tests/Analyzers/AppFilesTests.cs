using DotOS.Abi;
using DotOS.ApiNative;
using DotOS.FileSystemSubsystem;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.ShellSubsystem;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.Analyzers.Permissions;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>What ApiNative gives apps of files (#74, #227), with the real FileSystem and Permissions subsystems and an owner that the test plays.</summary>
[Collection(BlockCollection.Name)]
public sealed class AppFilesTests
{
    private const FileRights ReadWrite = FileRights.Read | FileRights.Write;
    private const string Everything = "data = write, shared-read, shared-write";
    private const string MayRead = "May the app app read the files that apps share?";
    private const string MayWrite = "May the app app change and delete the files that apps share?";

    private readonly PlayedOwner _owner = new();
    private readonly FileSystemHarness _system = new();
    private readonly SlowTree _tree = new();
    private readonly AppFiles _files;

    public AppFilesTests()
    {
        Assert.Equal(Status.Ok, SystemLayout.Make(_system.Mount(_tree), 1));
        _files = Start();
    }

    [Fact]
    public void WithoutAWordInItsManifestAnAppReadsItsOwnFilesAndNoMore()
    {
        var root = _system.Directory(ServiceRoles.Admin);
        Assert.Equal(Status.Ok, root.MakeDirectory("/Data/app"));
        Assert.Equal(Status.Ok, root.OpenFile("/Data/app/f", ReadWrite, FileCreation.Always, out _));
        var run = Run(1);
        var own = Own(run, "");
        Assert.Equal(Status.Ok, own.Stat("f", out _));
        Assert.Equal(Status.Ok, own.OpenFile("f", FileRights.Read, FileCreation.Never, out _));
        CannotChange(own, "f");
        Assert.Equal(Status.NotFound, _files.OpenShared(run, Parse("data = write"), ReadWrite, out _, out _));
        Assert.Empty(_owner.Questions);
        // The directory is there for it also when nothing ever was in it.
        Assert.Equal(Status.Ok, Own(new FilesRun(2, "other"), "").Stat("", out _));
    }

    [Fact]
    public void WritingItsOwnFilesIsGivenWithoutAQuestionAndCanBeTakenAway()
    {
        var run = Run(1);
        var own = Own(run, Everything);
        Assert.Equal(Status.Ok, own.OpenFile("f", ReadWrite, FileCreation.Always, out var file));
        Assert.Empty(_owner.Questions);
        Assert.False(_files.Check(run, Parse(Everything)));

        Decide(AppPermissions.DataWrite, PermissionState.Refused);
        Assert.True(_files.Check(run, Parse(Everything)));
        Assert.Equal(Status.PeerDied, file.Length(out _));
        Assert.Equal(Status.PeerDied, own.Stat("f", out _));
        own = Own(run, Everything);
        CannotChange(own, "f");
        // Nothing more to take. And when it is given back, what it has stays, and what it asks for next can write.
        Assert.False(_files.Check(run, Parse(Everything)));
        Decide(AppPermissions.DataWrite, PermissionState.Allowed);
        Assert.False(_files.Check(run, Parse(Everything)));
        Assert.Equal(Status.Ok, own.Stat("f", out _));
        Assert.Equal(Status.Ok, Own(run, Everything).Remove("f"));
    }

    [Fact]
    public void TheOwnerIsAskedAboutEachUseOfTheSharedFilesByItself()
    {
        var run = Run(1);
        Assert.Equal(Status.Ok, Shared(run, FileRights.Read, out var reader, out var allowed));
        Assert.Equal(FileRights.Read, allowed);
        Assert.Equal([MayRead], _owner.Questions);
        CannotChange(reader, "f");

        _owner.Answer = PromptAnswer.No;
        Assert.Equal(Status.Ok, Shared(run, ReadWrite, out var both, out allowed));
        Assert.Equal(FileRights.Read, allowed);
        CannotChange(both, "f");
        Assert.Equal(Status.MissingRights, Shared(run, FileRights.Write, out _, out _));
        Assert.Equal([MayRead, MayWrite], _owner.Questions);
        // A no is no reason to take away what it was allowed.
        Assert.Equal(Status.Ok, reader.Stat("", out _));
        // Only what the manifest has is asked about.
        Assert.Equal(Status.NotFound, Shared(Run(2), FileRights.Write, out _, out _, "data = shared-read"));
        Assert.Equal(Status.NotFound, Shared(Run(2), FileRights.None, out _, out _));
        Assert.Equal(2, _owner.Questions.Count);
    }

    [Fact]
    public void AnAppThatMayOnlyWriteThereCannotLook()
    {
        Assert.Equal(Status.Ok, _system.Directory(ServiceRoles.Admin).OpenFile("/Shared/f", ReadWrite, FileCreation.Always, out _));
        Assert.Equal(Status.Ok, Shared(Run(1), ReadWrite, out var shared, out var allowed, "data = shared-write"));
        Assert.Equal(FileRights.Write, allowed);
        Assert.Equal([MayWrite], _owner.Questions);
        ulong position = 0;
        Assert.Equal(Status.MissingRights, shared.Next(ref position, out _));
        Assert.Equal(Status.MissingRights, shared.Stat("f", out _));
        Assert.Equal(Status.MissingRights, shared.OpenFile("f", FileRights.Read, FileCreation.Never, out _));
        Assert.Equal(Status.Ok, shared.OpenFile("mine", FileRights.Write, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write([1, 2, 3]));
        Assert.Equal(Status.Ok, shared.Remove("f"));
    }

    [Fact]
    public void AppsShareOneDirectoryAndNothingElse()
    {
        var one = Run(1);
        var other = new FilesRun(2, "other");
        Own(one, Everything);
        Assert.Equal(Status.Ok, Shared(one, ReadWrite, out var ones, out _));
        Assert.Equal(Status.Ok, Shared(other, ReadWrite, out var others, out _));
        Assert.Equal(Status.Ok, ones.OpenFile("f", ReadWrite, FileCreation.Always, out var file));
        Assert.Equal(Status.Ok, file.Write([7]));
        Assert.Equal(Status.Ok, others.OpenFile("f", FileRights.Read, FileCreation.Never, out var same));
        foreach (var path in new[] { "../Data/app", "/../Data", "/Data", "Data", "/Shared", "/System", "/Apps", "/Volumes", ".." })
            Assert.NotEqual(Status.Ok, others.Stat(path, out _));
        Assert.Equal(Status.MissingRights, others.Remove(""));

        // One ends, and what it left stays, with the other's session to it.
        AppFiles.Close(_files.End(one));
        Assert.Equal(Status.PeerDied, file.Length(out _));
        var bytes = new byte[2];
        Assert.Equal(Status.Ok, same.Read(bytes, out var read));
        Assert.Equal((1, 7), (read, bytes[0]));
        Assert.Empty(_files.End(one));
    }

    [Fact]
    public void WhatTheOwnerTakesAwayIsClosedAndTheRestIsStillThere()
    {
        var run = Run(1);
        var own = Own(run, Everything);
        Assert.Equal(Status.Ok, Shared(run, ReadWrite, out var shared, out _));
        Assert.Equal(Status.Ok, shared.OpenFile("f", FileRights.Write, FileCreation.Always, out var file));
        _owner.Questions.Clear();
        Decide(AppPermissions.SharedWrite, PermissionState.Refused);
        Assert.True(_owner.WasChanged());
        Assert.True(_files.Check(run, Parse(Everything)));
        Assert.Equal((Status.PeerDied, Status.PeerDied), (file.Flush(), shared.Stat("", out _)));
        Assert.Equal(Status.Ok, own.Stat("", out _));
        Assert.Equal(Status.Ok, Shared(run, ReadWrite, out shared, out var allowed));
        Assert.Equal(FileRights.Read, allowed);
        Decide(AppPermissions.SharedRead, PermissionState.Refused);
        Assert.True(_files.Check(run, Parse(Everything)));
        Assert.Equal(Status.PeerDied, shared.Stat("", out _));
        Assert.Equal(Status.MissingRights, Shared(run, ReadWrite, out _, out _));
        Assert.Empty(_owner.Questions);
    }

    [Fact]
    public void WhenTheDecisionsCannotBeReadNothingIsGivenAndNothingTaken()
    {
        var run = Run(1);
        var own = Own(run, Everything);
        Assert.Equal(Status.Ok, Shared(run, ReadWrite, out var shared, out _));
        _owner.IsConfigBroken = true;
        Assert.False(_files.Check(run, Parse(Everything)));
        Assert.Equal(Status.Ok, own.OpenFile("f", ReadWrite, FileCreation.Always, out _));
        Assert.Equal(Status.Ok, shared.Stat("", out _));
        CannotChange(Own(Run(2), Everything), "f");
        Assert.Equal(Status.MissingRights, Shared(Run(2), ReadWrite, out _, out _));
    }

    [Fact]
    public void AnAppThatEndsWhileItsSessionIsMadeLeavesNothingOpen()
    {
        var run = Run(1);
        // While the owner is asked, and then while the disk is slow.
        _owner.WhileAsked = () => _files.End(run);
        Assert.Equal(Status.Ok, Shared(run, FileRights.Read, out _, out _));
        AppFiles.Close(_files.End(run));
        Assert.Equal(0, _system.Sessions.Count);
        var other = Run(2);
        _tree.BeforeLookup = () => _files.End(other);
        Assert.Equal(Status.PeerDied, _files.OpenOwn(other, Parse(Everything), out var session));
        _tree.BeforeLookup = null;
        Assert.False(session.IsValid);
        Assert.Equal(0, _system.Sessions.Count);
        Own(other, Everything);
    }

    [Fact]
    public void OneThatIsTakenAwayWhileItIsMadeIsNotGiven()
    {
        var run = Run(1);
        _tree.BeforeLookup = () =>
        {
            _tree.BeforeLookup = null;
            Decide(AppPermissions.DataWrite, PermissionState.Refused);
            Assert.False(_files.Check(run, Parse(Everything)));
            // One call at a time.
            Assert.Equal(Status.WouldBlock, _files.OpenOwn(run, Parse(Everything), out _));
        };
        Assert.Equal(Status.WouldBlock, _files.OpenOwn(run, Parse(Everything), out _));
        Assert.Equal(0, _system.Sessions.Count);
        CannotChange(Own(run, Everything), "f");
    }

    [Fact]
    public void AnAppUsesUpOnlyItsOwnPartOfTheSharedSessions()
    {
        Assert.Equal(Status.Ok, Shared(Run(1), ReadWrite, out var greedy, out _));
        var count = 2;                          // the one that is kept, and the one it has
        while (greedy.OpenFile("f", ReadWrite, FileCreation.IfMissing, out _) == Status.Ok)
            count++;
        Assert.Equal(SessionTable.MaxShared, count);
        Assert.Equal(Status.Ok, Shared(Run(2), ReadWrite, out var other, out _));
        Assert.Equal(Status.Ok, other.OpenFile("f", ReadWrite, FileCreation.IfMissing, out _));
        // As many apps as there can be, each with all it can have, leave the owner's part.
        Assert.True((AppTable.MaxApps * (SessionTable.MaxForApp + SessionTable.MaxShared)) + SessionTable.MaxForHolder <= SessionTable.MaxSessions);
    }

    [Fact]
    public void ANewApiNativeClosesWhatTheOldOneHadOpen()
    {
        var own = Own(Run(1), Everything);
        Assert.Equal(Status.Ok, Shared(Run(1), ReadWrite, out var shared, out _));
        var next = Start();
        Assert.Equal(Status.Ok, next.OpenOwn(Run(2), Parse(Everything), out _));
        Assert.Equal((Status.PeerDied, Status.PeerDied), (own.Stat("", out _), shared.Stat("", out _)));
        Assert.False(next.Use(default, default));
        Assert.Equal(Status.NotFound, new AppFiles(_owner.Grants).OpenOwn(Run(3), Parse(""), out _));
        Assert.Equal(Status.InvalidArgument, next.OpenOwn(new FilesRun(4, "../other"), Parse(""), out _));
    }

    [Fact]
    public void ReadingItsOwnFilesCannotBeDenied()
    {
        var lines = new List<string>();
        var permissions = new PermissionCommands(new AppRights(_owner.Deciding, new AppNetworksTests.PlayedApps(), _ => null), lines.Add);
        permissions.Run(["app", "deny", "server", "data-read"]);
        permissions.Run(["app", "allow", "server", "data-shared-read"]);
        Assert.Equal(["every app can read its own files; that cannot be changed", "server does not ask for that, so it cannot have it"], lines);
    }

    private AppFiles Start()
    {
        var files = new AppFiles(_owner.Grants);
        Assert.True(files.Use(_system.Directory(ServiceRoles.AppData).Session, _system.Directory(ServiceRoles.SharedFiles).Session));
        return files;
    }

    private static void CannotChange(OpenedDirectory directory, string file)
    {
        Assert.Equal(Status.MissingRights, directory.OpenFile("new", FileRights.Read, FileCreation.Always, out _));
        Assert.Equal(Status.MissingRights, directory.OpenFile(file, FileRights.Write, FileCreation.Never, out _));
        Assert.Equal(Status.MissingRights, directory.OpenDirectory("", ReadWrite, out _));
        Assert.Equal(Status.MissingRights, directory.MakeDirectory("new"));
        Assert.Equal(Status.MissingRights, directory.Rename(file, "new"));
        Assert.Equal(Status.MissingRights, directory.Remove(file));
    }

    private void Decide(AppPermissions permission, PermissionState state) => Assert.Equal(Status.Ok, _owner.Deciding.Decide("app", permission, "", state));

    private static FilesRun Run(ulong app) => new(app, "app");

    private OpenedDirectory Own(FilesRun run, string manifest)
    {
        Assert.Equal(Status.Ok, _files.OpenOwn(run, Parse(manifest), out var session));
        return new OpenedDirectory(session);
    }

    // The owner answers everything.
    private Status Shared(FilesRun run, FileRights wanted, out OpenedDirectory directory, out FileRights allowed, string manifest = Everything)
    {
        Status status;
        Endpoint session;
        for (var questions = 0; (status = _files.OpenShared(run, Parse(manifest), wanted, out session, out allowed)) == Status.WouldBlock && questions < 3; questions++)
            _owner.RunThreads();
        directory = status == Status.Ok ? new OpenedDirectory(session) : null!;
        return status;
    }

    private static AppManifest Parse(string text)
    {
        Assert.True(AppManifest.TryParse(text, out var manifest, out var error), error);
        return manifest;
    }

    private sealed class SlowTree() : MemoryTree(100_000)
    {
        public Action? BeforeLookup { get; set; }

        public override Status Lookup(ulong directory, string name, out ulong node)
        {
            BeforeLookup?.Invoke();
            return base.Lookup(directory, name, out node);
        }
    }
}
