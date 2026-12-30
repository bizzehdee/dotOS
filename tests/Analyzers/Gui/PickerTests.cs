using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.PickerSubsystem;
using DotOS.Sdk.Testing;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.FileSystem;
using DotOS.Tests.TestFileSystem;
using Xunit;

namespace DotOS.Tests.Analyzers.Gui;

/// <summary>The system's file dialog (#186), over the real FileSystem and at a display that the test plays: who gets which file, and who gets none.</summary>
[Collection(BlockCollection.Name)]
public sealed class PickerTests : IDisposable
{
    private const ulong App = 7;
    private const ulong Other = 8;

    private readonly HostApi _app = HostApi.Start("picker");
    private readonly FileSystemHarness _files = new();
    private readonly GuiWindowTests.Screen _screen = new();
    private readonly Notification _asked;
    private readonly PickRequests _requests;
    private readonly PickerProxy _picker;
    private readonly PickerProxy _stranger;
    private readonly OpenedDirectory _admin;
    private bool _isClosed;

    public PickerTests()
    {
        _files.Mount(new MemoryTree(100_000));
        _files.Mount(new MemoryTree(100_000), "Volumes", "stick");
        _admin = _files.Directory(ServiceRoles.Admin);
        foreach (var path in new[] { "/System", "/Data", "/Home", "/Home/letters", "/Volumes/stick/photos" })
            Assert.Equal(Status.Ok, _admin.MakeDirectory(path));
        foreach (var path in new[] { "/System/secret", "/Home/a.txt", "/Home/letters/b.txt" })
        {
            Assert.Equal(Status.Ok, _admin.OpenFile(path, FileRights.Write, FileCreation.Always, out var made));
            Assert.Equal(Status.Ok, made.Write("text"u8));
            made.Close();
        }

        _app.GrantWindows(HostIpc.Serve(new AppDisplayDispatcher(_screen)));
        _asked = Notification.Create(out _);
        _requests = new PickRequests(_asked);
        var endpoint = HostIpc.Serve(new PickerDispatcher(_requests), IPicker.ApiNativeBadge);
        _picker = new PickerProxy(endpoint);
        _stranger = new PickerProxy(HostIpc.WithBadge(endpoint, 2));
    }

    public void Dispose() => _app.Dispose();

    [Fact]
    public void AnAppGetsWhatWasPickedAndNothingElse()
    {
        var done = Ask(App, PickKind.Read);
        Assert.Equal(Status.WouldBlock, _picker.Take(App, out _, out _));
        var window = Open();
        Press(window, KeyCode.Down, KeyCode.Down, KeyCode.Down, KeyCode.Enter);

        Assert.Equal(Status.Ok, done.Wait(1, out var bits));
        Assert.Equal(IPicker.DoneBit, bits);
        Assert.Equal(Status.NotFound, _picker.Take(Other, out _, out _));
        Assert.Equal(Status.Ok, _picker.Take(App, out var session, out var name));
        Assert.Equal("a.txt", name);
        Assert.Equal(Status.NotFound, _picker.Take(App, out _, out _));
        Assert.Equal(Status.Ok, OpenedFile.From(session, out var file));
        var bytes = new byte[10];
        Assert.Equal((Status.Ok, 4), (file.Read(bytes, out var count), count));
        Assert.Equal(Status.MissingRights, file.Write("no"u8));

        // It goes with the app.
        Assert.Equal(Status.Ok, _picker.End(App));
        Assert.Equal(Status.PeerDied, file.Read(bytes, out _));
    }

    [Fact]
    public void AFileIsSavedWhereThePersonSays()
    {
        Ask(App, PickKind.Save, "new.txt");
        var window = Open();
        Press(window, KeyCode.Enter);
        Assert.Equal(Status.Ok, _picker.Take(App, out var session, out var name));
        Assert.Equal("new.txt", name);
        Assert.Equal(Status.Ok, OpenedFile.From(session, out var file));
        Assert.Equal(Status.Ok, file.Write("saved"u8));
        Assert.Equal(Status.Ok, _admin.Stat("/Home/new.txt", out var entry));
        Assert.Equal(5UL, entry.Length);
    }

    [Fact]
    public void AFolderIsAllThatIsInIt()
    {
        Ask(App, PickKind.Folder);
        var window = Open();
        // From /Home to the top, which cannot be picked, and back into it.
        Press(window, KeyCode.Down, KeyCode.Enter, KeyCode.Tab, KeyCode.Tab, KeyCode.Enter);
        Assert.Equal(Status.WouldBlock, _picker.Take(App, out _, out _));
        Press(window, KeyCode.Down, KeyCode.Enter, KeyCode.Tab, KeyCode.Tab, KeyCode.Enter);
        Assert.Equal(Status.Ok, _picker.Take(App, out var session, out var name));
        Assert.Equal("Home", name);
        var folder = new OpenedDirectory(session);
        Assert.Equal(Status.Ok, folder.OpenFile("letters/b.txt", FileRights.Read | FileRights.Write, FileCreation.Never, out _));
        Assert.Equal(Status.InvalidArgument, folder.OpenFile("../System/secret", FileRights.Read, FileCreation.Never, out _));
    }

    [Fact]
    public void WhatIsTypedBeforeItIsSeenPicksNothing()
    {
        Ask(App, PickKind.Save, "new.txt");
        var window = Open(isQuiet: true);
        Press(window, KeyCode.Enter, KeyCode.Enter);
        _app.Advance(PickWindow.QuietNanoseconds / 2);
        Press(window, KeyCode.Enter);
        Assert.True(window.IsQuiet);
        Assert.Equal(Status.WouldBlock, _picker.Take(App, out _, out _));
        Assert.Equal(Status.NotFound, _admin.Stat("/Home/new.txt", out _));
        _app.Advance(PickWindow.QuietNanoseconds);
        _app.RunEvents();
        Assert.False(window.IsQuiet);
        Press(window, KeyCode.Enter);
        Assert.Equal(Status.Ok, _picker.Take(App, out _, out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhoeverPicksNothingGivesNothing(bool byKey)
    {
        var done = Ask(App, PickKind.Change);
        Open();
        if (byKey)
            _screen.Tell(WindowEventKind.KeyDown, code: KeyCode.Escape);
        else
            _screen.Tell(WindowEventKind.CloseWanted);
        _app.RunEvents();
        Assert.True(_isClosed);
        Assert.True(_screen.IsClosed);
        Assert.Equal(Status.Ok, done.Wait(1, out _));
        Assert.Equal(Status.NotFound, _picker.Take(App, out var session, out _));
        Assert.False(session.IsValid);
        // And may be asked again.
        Ask(App, PickKind.Change);
    }

    [Fact]
    public void AnAppThatEndsTakesItsQuestionAlong()
    {
        Ask(App, PickKind.Read);
        var window = Open();
        Assert.Equal(Status.Ok, _picker.End(App));
        window.CloseIfOver();
        Assert.True(_isClosed);
        Assert.True(_screen.IsClosed);
        Assert.Equal(Status.NotFound, _picker.Take(App, out _, out _));

        // Also before there is a window; and all of them.
        Ask(App, PickKind.Read);
        Ask(Other, PickKind.Read);
        Assert.Equal(Status.Ok, _picker.End(IPicker.AllApps));
        Assert.Null(_requests.Next());
    }

    [Fact]
    public void ThereAreLimits()
    {
        for (var app = App; app < App + PickRequests.MaxRequests; app++)
            Ask(app, PickKind.Read);
        Assert.Equal(Status.AlreadyExists, TryAsk(_picker, App));
        Assert.Equal(Status.QuotaExceeded, TryAsk(_picker, 100));
        _picker.End(IPicker.AllApps);

        var sessions = new List<Endpoint>();
        for (var i = 0; i < IPicker.MaxOpen; i++)
        {
            Ask(App, PickKind.Read);
            Press(Open(), KeyCode.Down, KeyCode.Down, KeyCode.Down, KeyCode.Enter);
            Assert.Equal(Status.Ok, _picker.Take(App, out var session, out _));
            sessions.Add(session);
        }

        Assert.Equal(Status.QuotaExceeded, TryAsk(_picker, App));
        Assert.Equal(Status.Ok, TryAsk(_picker, Other));
        // One that the app has closed does not count.
        new FileSystemProxy(sessions[3]).Close();
        Assert.Equal(Status.Ok, TryAsk(_picker, App));
    }

    [Fact]
    public void OnlyApiNativeAsksAndOnlyForNames()
    {
        Assert.Equal(Status.MissingRights, TryAsk(_stranger, App));
        Assert.Equal(Status.MissingRights, _stranger.Take(App, out _, out _));
        Assert.Equal(Status.MissingRights, _stranger.End(App));
        foreach (var name in new[] { "a/b", "a\\b", "a\nb", new string('a', 256) })
            Assert.Equal(Status.InvalidArgument, TryAsk(_picker, App, name));
        Assert.Null(_requests.Next());
    }

    private Notification Ask(ulong app, PickKind kind, string name = "")
    {
        var done = Notification.Create(out _);
        Assert.Equal(Status.Ok, _picker.Ask(app, "text-app", kind, name, done.ForSignalling(out _)));
        return done;
    }

    private static Status TryAsk(PickerProxy picker, ulong app, string name = "") =>
        picker.Ask(app, "text-app", PickKind.Read, name, Notification.Create(out _).ForSignalling(out _));

    private PickWindow Open(bool isQuiet = false)
    {
        var request = _requests.Next();
        Assert.NotNull(request);
        Assert.Equal(Status.Ok, TrueTypeFont.Read(FontTests.SystemFont("sans.ttf"), out var sans));
        var font = sans.At(14);
        Assert.Equal(Status.Ok, PickWindow.Open(request, _requests, _files.Directory(ServiceRoles.PickedFiles), Theme.Light(font, font), out var window));
        _isClosed = false;
        window!.Closed += () => _isClosed = true;
        _app.RunEvents();
        if (!isQuiet)
        {
            _app.Advance(PickWindow.QuietNanoseconds);
            _app.RunEvents();
        }

        Assert.False(_isClosed);
        return window;
    }

    private void Press(PickWindow window, params KeyCode[] keys)
    {
        foreach (var key in keys)
        {
            _screen.Tell(WindowEventKind.KeyDown, code: key);
            _app.RunEvents();
        }
    }
}
