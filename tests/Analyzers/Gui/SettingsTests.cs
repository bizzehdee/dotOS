using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.SettingsSubsystem;
using DotOS.Subsystems;
using DotOS.Tests.Analyzers.Block;
using DotOS.Tests.Analyzers.Permissions;
using Xunit;

namespace DotOS.Tests.Analyzers.Gui;

/// <summary>Settings (#99) over the real Permissions subsystem and a Config that the test plays.</summary>
[Collection(BlockCollection.Name)]
public sealed class SettingsTests : IDisposable
{
    private readonly HostApi _app = HostApi.Start("settings");
    private readonly GuiWindowTests.Screen _screen = new();
    private readonly PlayedOwner _owner = new();
    private readonly PlayedConfig _config = new();

    public void Dispose() => _app.Dispose();

    [Theory]
    [InlineData("system.input", "keymap", true)]
    [InlineData("system.input", "pointer-speed", true)]
    [InlineData("system.display", "lock-minutes", true)]
    [InlineData("system.power", "profile", true)]
    [InlineData("system.power", "lock-minutes", false)]
    [InlineData("system.display", "screen-lock", false)]
    [InlineData("system.input", "lock-minutes", false)]
    [InlineData("system.network", "address-secret", false)]
    [InlineData("app.input", "keymap", false)]
    [InlineData(null, null, false)]
    public void OnlyTheOwnersSettingsAreAmongThem(string? section, string? key, bool expected) => Assert.Equal(expected, OwnerSettings.Has(section, key));

    [Fact]
    public void ThePersonChoosesAndItCountsAtOnce()
    {
        var window = Open();
        Assert.Equal(["US", "100 %", "10 min", "Balanced"], Chosen(window));
        // UK, then 200 %, then Never: from one row to the next by Tab.
        Tab(window, 2);
        Tab(window, 4);
        Tab(window, 6);
        Assert.Equal(["UK", "200 %", "Never", "Balanced"], Chosen(window));
        Assert.Equal(["system.display/lock-minutes=0", "system.input/keymap=uk", "system.input/pointer-speed=200", "system.power/profile=balanced"], _config.Settings.Select(each => each.Key + "=" + each.Value));

        // What fails is said, and the choice stays.
        _config.IsGone = true;
        Press(window, KeyCode.Space);
        Assert.Equal("That could not be changed (9).", window.Message);
        Assert.Equal(["UK", "200 %", "Never", "Balanced"], Chosen(window));

        _config.IsGone = false;
        Tab(window, 1);
        Assert.Equal(["UK", "200 %", "Never", "Save power"], Chosen(window));
        Assert.Equal("saver", _config.Settings["system.power/profile"]);
    }

    [Fact]
    public void WhatAnAppMayDoIsTakenAwayAndGivenBack()
    {
        var window = Open();
        // blocked, quiet, server
        window.Window.Surface.Focus(Lists(window)[0]);
        Press(window, KeyCode.End);
        Assert.Equal(["yes: use the terminal", "asks first: talk to the local network", "asks first: let others connect to it"], Lines(window));
        Press(window, KeyCode.Tab, KeyCode.Down);
        Press(window, KeyCode.Tab, KeyCode.Tab, KeyCode.Enter);
        Assert.Equal("no: talk to the local network", Lines(window)[1]);
        Assert.Equal((Status.Ok, PermissionState.Refused), (_owner.Deciding.StateOf("server", AppPermissions.NetworkLocal, "", out var state), state));
        Press(window, KeyCode.Tab, KeyCode.Enter);
        Assert.Equal("asks first: talk to the local network", Lines(window)[1]);
        window.Window.Surface.Focus(Lists(window)[0]);
        Press(window, KeyCode.Up);
        Assert.Equal("quiet asks for nothing.", window.Message);
        Assert.Empty(Lines(window));
    }

    private SettingsWindow Open()
    {
        _app.GrantScreen(HostIpc.Serve(new AppDisplayDispatcher(_screen)));
        Assert.Equal(Status.Ok, TrueTypeFont.Read(FontTests.SystemFont("sans.ttf"), out var sans));
        var rights = new AppRights(_owner.Deciding, new AppNetworksTests.PlayedApps(), index => index == 0 ? "quiet" : null);
        Assert.Equal(Status.Ok, SettingsWindow.Open(_config, rights, Theme.Light(sans.At(14), sans.At(14)), out var window));
        _app.RunEvents();
        return window!;
    }

    private static string[] Chosen(SettingsWindow window) => [.. All(window.Window.Content).OfType<Button>().Where(button => button.IsOn).Select(button => button.Text)];

    private static ListBox[] Lists(SettingsWindow window) => [.. All(window.Window.Content).OfType<ListBox>()];

    private static string[] Lines(SettingsWindow window) => Lists(window)[1] is var list ? [.. Enumerable.Range(0, list.Count).Select(i => list[i])] : [];

    private static IEnumerable<Widget> All(Widget widget) => Enumerable.Range(0, widget.ChildCount).SelectMany(i => All(widget.ChildAt(i))).Prepend(widget);

    private void Tab(SettingsWindow window, int times)
    {
        for (var i = 0; i < times; i++)
            Press(window, KeyCode.Tab);
        Press(window, KeyCode.Space);
    }

    private void Press(SettingsWindow window, params KeyCode[] codes)
    {
        foreach (var code in codes)
            _screen.Tell(WindowEventKind.KeyDown, code: code);
        _app.RunEvents();
    }

    private sealed class PlayedConfig : IConfig
    {
        public SortedDictionary<string, string> Settings { get; } = new(StringComparer.Ordinal)
        {
            ["system.input/keymap"] = "us", ["system.input/pointer-speed"] = "100", ["system.display/lock-minutes"] = "10", ["system.power/profile"] = "balanced",
        };

        public bool IsGone { get; set; }

        public Status SetFor(string section, string key, string value)
        {
            if (IsGone || !OwnerSettings.Has(section, key))
                return IsGone ? Status.PeerDied : Status.MissingRights;
            Settings[section + "/" + key] = value;
            return Status.Ok;
        }

        public Status GetFor(string section, string key, out string value)
        {
            value = OwnerSettings.Has(section, key) ? Settings[section + "/" + key] : string.Empty;
            return value.Length != 0 ? Status.Ok : Status.MissingRights;
        }

        public Status Section(string name, string schema, out Endpoint section) => throw new NotSupportedException();

        public Status Get(string key, out string value) => throw new NotSupportedException();

        public Status Set(string key, string value) => throw new NotSupportedException();

        public Status Watch(Notification ready) => throw new NotSupportedException();

        public Status Finish(Notification done) => throw new NotSupportedException();

        public Status IsLoaded(out bool isLoaded) => throw new NotSupportedException();
    }
}
