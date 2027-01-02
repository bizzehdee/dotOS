using DotOS.Abi;
using DotOS.ApiNative;
using DotOS.Interfaces;
using DotOS.Subsystems;
using DotOS.Ipc;
using DotOS.ShellSubsystem;
using DotOS.Tests.Analyzers.Permissions;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>What ApiNative gives apps of the network (#91), with the real Permissions subsystem (#213) and an owner that the test plays.</summary>
public sealed class AppNetworksTests
{
    private const string Server = "network = machine, local\nlisten = tcp/80";
    private const AppAccess Reaches = AppAccess.Machine | AppAccess.Local;
    private const AppAccess All = Reaches | AppAccess.Internet;

    private readonly PlayedOwner _owner = new();
    private readonly List<(ulong App, AppAccess Access)> _given = [];
    private readonly List<ulong> _ended = [];
    private readonly AppNetworks _networks;

    public AppNetworksTests() => _networks = Start();

    [Fact]
    public void WithoutAManifestThatSaysSoThereIsNone()
    {
        Assert.Equal(Status.NotFound, Try(Run(1), "services = time", out _));
        Assert.Equal(Status.NotFound, Try(Run(1), Server, out _, AppAccess.Internet));
        Assert.Empty(_given);
        Assert.Empty(_owner.Questions);
        Assert.Equal(Status.NotFound, new AppNetworks(_owner.Grants).Open(Run(1), Parse(Server), All, out _, out _));
    }

    // #223: each part is off until the owner says yes to it.
    [Fact]
    public void EachPartIsAskedAboutByItself()
    {
        const string everywhere = "network = machine, local, internet";
        var run = Run(1);
        Assert.Equal(Status.WouldBlock, Try(run, everywhere, out _));
        Assert.Empty(_given);
        _owner.RunThreads();
        // One question at a time, and the app has nothing before the last is answered.
        Assert.Single(_owner.Questions);
        _owner.Answer = PromptAnswer.No;
        Assert.Equal(Status.WouldBlock, Try(run, everywhere, out _));
        _owner.RunThreads();
        Assert.Empty(_given);
        _owner.Answer = PromptAnswer.OnlyThisTime;
        Assert.Equal(Status.WouldBlock, Try(run, everywhere, out _));
        _owner.RunThreads();
        Assert.Equal(["May the app app talk to other programs on this machine?", "May the app app talk to the local network?", "May the app app talk to the internet?"], _owner.Questions);
        Assert.Equal(Status.Ok, Try(run, everywhere, out var allowed));
        Assert.Equal(AppAccess.Machine | AppAccess.Internet, allowed);
        Assert.Equal((1UL, AppAccess.Machine | AppAccess.Internet), _given.Single());

        // The yes and the no are for the next run, too. The third was for this one.
        _owner.Grants.End(1);
        Assert.Equal(Status.WouldBlock, Try(Run(2), everywhere, out _));
        _owner.RunThreads();
        Assert.Equal(4, _owner.Questions.Count);
        Assert.Equal("May the app app talk to the internet?", _owner.Questions[^1]);
    }

    [Fact]
    public void AnAppCanAskForNoMoreThanItNeeds()
    {
        var run = Run(1);
        Assert.Equal(AppAccess.Local, Open(run, Server, AppAccess.Local));
        Assert.Equal(["May the app app talk to the local network?"], _owner.Questions);
        Assert.Equal((1UL, AppAccess.Local), _given.Single());
        // Later it wants the other as well, and what it had stays.
        Assert.Equal(Reaches, Open(run, Server, AppAccess.Machine));
        Assert.Equal((1UL, Reaches), _given[^1]);
        Assert.Empty(_ended);
    }

    [Fact]
    public void WithoutAYesThereIsNoNetwork()
    {
        _owner.Answer = PromptAnswer.No;
        Assert.Equal(Status.MissingRights, Answered(Run(1), Server, out _));
        Assert.Equal(Status.MissingRights, Try(Run(2), Server, out _));
        Assert.Equal(2, _owner.Questions.Count);
        // Nobody answered: the same, until the app starts anew.
        Decide(AppPermissions.NetworkLocal, PermissionState.NotDecided);
        _owner.Answered = Status.TimedOut;
        Assert.Equal(Status.MissingRights, Answered(Run(3), Server, out _));
        Assert.Equal(Status.MissingRights, Try(Run(3), Server, out _));
        Assert.Equal(Status.WouldBlock, Try(Run(4), Server, out _));
        Assert.Empty(_given);
    }

    [Fact]
    public void ItsSessionAllowsListeningOnceTheOwnerDoes()
    {
        var run = Open(1, Server);
        Assert.Equal((1UL, Reaches), _given.Single());
        _owner.Questions.Clear();
        Assert.Equal(Status.WouldBlock, Allow(run));
        _owner.RunThreads();
        Assert.Equal(["May others on this machine or the local network connect to the app app, at TCP 80?"], _owner.Questions);
        Assert.Equal(Status.Ok, Allow(run));
        Assert.Equal((1UL, Reaches | AppAccess.Listen), _given[^1]);

        // The next time it has that at once. A new version that wants another port has not.
        Open(2, Server);
        Assert.Equal((2UL, Reaches | AppAccess.Listen), _given[^1]);
        Open(3, "network = machine, local\nlisten = tcp/80, tcp/81");
        Assert.Equal((3UL, Reaches), _given[^1]);
        Assert.Single(_owner.Questions);
    }

    [Fact]
    public void ListeningIsAskedAboutForThisMachineToo()
    {
        const string inside = "network = machine\nlisten = tcp/80";
        var run = Open(1, inside);
        Assert.Equal((1UL, AppAccess.Machine), _given.Single());
        Assert.Equal(Status.MissingRights, Allow(run, "network = machine"));         // no port
        Assert.Equal(Status.WouldBlock, Allow(run, inside));
        _owner.RunThreads();
        Assert.Equal("May others on this machine connect to the app app, at TCP 80?", _owner.Questions[^1]);
        Assert.Equal(Status.Ok, Allow(run, inside));
        Assert.Equal((1UL, AppAccess.Machine | AppAccess.Listen), _given[^1]);
    }

    [Fact]
    public void WhatTheOwnerTakesAwayIsGoneAtOnce()
    {
        var run = Open(1, Server);
        _owner.Questions.Clear();
        Assert.False(_networks.Check(run, Parse(Server)));
        Decide(AppPermissions.NetworkLocal, PermissionState.Refused);
        Assert.True(_owner.WasChanged());
        Assert.True(_networks.Check(run, Parse(Server)));
        Assert.Equal([1UL], _ended);
        // The rest it still gets.
        Assert.Equal(AppAccess.Machine, Open(run, Server));
        Assert.Equal((1UL, AppAccess.Machine), _given[^1]);
        Assert.False(_networks.Check(run, Parse(Server)));

        Decide(AppPermissions.NetworkMachine, PermissionState.Refused);
        Assert.True(_networks.Check(run, Parse(Server)));
        Assert.Equal(Status.MissingRights, Try(run, Server, out _));
        Assert.Equal(Status.MissingRights, Allow(run));
        Assert.Empty(_owner.Questions);
    }

    [Fact]
    public void ListeningCanBeTakenAwayAlone()
    {
        var run = Open(1, Server);
        Allow(run);
        _owner.RunThreads();
        Assert.Equal(Status.Ok, Allow(run));
        Decide(AppPermissions.Listen, PermissionState.Refused);
        Assert.True(_networks.Check(run, Parse(Server)));
        Open(run, Server);
        Assert.Equal((1UL, Reaches), _given[^1]);
        Assert.Equal(Status.MissingRights, Allow(run));
    }

    [Fact]
    public void WhenTheDecisionCannotBeReadThereIsNoNetwork()
    {
        _owner.IsConfigBroken = true;
        Assert.Equal(Status.MissingRights, Try(Run(1), Server, out _));
        Assert.Empty(_given);
        // One that runs keeps what it has until it is known again.
        _owner.IsConfigBroken = false;
        var run = Open(2, Server);
        _owner.IsConfigBroken = true;
        Assert.False(_networks.Check(run, Parse(Server)));
        Assert.Empty(_ended);
    }

    [Fact]
    public void TheShellShowsAndBlocksApps()
    {
        var lines = new List<string>();
        var apps = new PlayedApps();
        var permissions = new PermissionCommands(new AppRights(_owner.Deciding, apps, index => index == 0 ? "quiet" : index == 1 ? "server" : null), lines.Add);
        var commands = new NetworkCommands(null, permissions, apps, (_, _) => false, lines.Add);
        commands.Run(["net", "block", "blocked"]);
        commands.Run(["net", "apps"]);
        Assert.Equal(["blocked has no network any more", "server: network-local: asks first, listen: asks first", "blocked: network-internet: no"], lines);
        lines.Clear();
        commands.Run(["net", "unblock", "blocked"]);
        commands.Run(["net", "block"]);
        Assert.Contains("has to ask again", lines[0]);
        Assert.StartsWith("usage: ", lines[1]);

        lines.Clear();
        permissions.Run(["app", "permissions"]);
        Assert.Equal(
        [
            "server", "  data-read: always   (read its own files)", "  console: yes   (use the terminal)", "  network-local: asks first   (talk to the local network)", "  listen: asks first   (let others connect to it)",
            "blocked", "  data-read: always   (read its own files)", "  network-internet: asks first   (talk to the internet)", "quiet asks for nothing", "  data-read: always   (read its own files)",
        ], lines);
        lines.Clear();
        permissions.Run(["app", "deny", "server", "console"]);
        permissions.Run(["app", "allow", "server", "listen"]);
        permissions.Run(["app", "allow", "server", "console"]);
        permissions.Run(["app", "forget", "server", "listen"]);
        permissions.Run(["app", "allow", "server", "gui"]);
        permissions.Run(["app", "deny", "server", "teleport"]);
        permissions.Run(["app", "deny", "nobody", "time"]);
        permissions.Run(["app", "deny", "server"]);
        Assert.Equal(["server: console: no", "server: listen: yes", "server: console: yes", "server: listen: asks first", "server does not ask for that, so it cannot have it"], lines[..5]);
        Assert.StartsWith("there is no permission teleport", lines[5]);
        Assert.Equal("there is no app nobody", lines[6]);
        Assert.StartsWith("usage: ", lines[7]);
    }

    private AppNetworks Start()
    {
        var networks = new AppNetworks(_owner.Grants);
        Assert.True(networks.Use(new PlayedNetwork(this)));
        return networks;
    }

    private void Decide(AppPermissions permission, PermissionState state) => Assert.Equal(Status.Ok, _owner.Deciding.Decide("app", permission, "", state));

    private static NetworkRun Run(ulong app) => new(app, "app");

    private NetworkRun Open(ulong app, string manifest)
    {
        var run = Run(app);
        Open(run, manifest);
        return run;
    }

    // The owner answers everything.
    private AppAccess Open(NetworkRun run, string manifest, AppAccess wanted = All)
    {
        Assert.Equal(Status.Ok, Answered(run, manifest, out var allowed, wanted));
        return allowed;
    }

    private Status Answered(NetworkRun run, string manifest, out AppAccess allowed, AppAccess wanted = All)
    {
        Status status;
        for (var questions = 0; (status = Try(run, manifest, out allowed, wanted)) == Status.WouldBlock && questions < 3; questions++)
            _owner.RunThreads();
        return status;
    }

    private Status Try(NetworkRun run, string manifest, out AppAccess allowed, AppAccess wanted = All) => _networks.Open(run, Parse(manifest), wanted, out _, out allowed);

    private Status Allow(NetworkRun run, string manifest = Server) => _networks.AllowListening(run, Parse(manifest));

    private static AppManifest Parse(string text)
    {
        Assert.True(AppManifest.TryParse(text, out var manifest, out var error), error);
        return manifest;
    }

    private sealed class PlayedNetwork(AppNetworksTests test) : INetwork
    {
        public Status OpenForApp(ulong app, AppAccess access, ReadOnlySpan<byte> ports, Notification life, out Endpoint session)
        {
            test._given.Add((app, access));
            session = new Endpoint(0x77);
            return Status.Ok;
        }

        public Status EndApp(ulong app)
        {
            test._ended.Add(app);
            return Status.Ok;
        }

        public Status NextInterface(ulong after, out ulong number, out string name, out bool isUp, out ulong hardwareAddress, out uint mtu) => throw new NotSupportedException();

        public Status AddressAt(ulong networkInterface, uint index, out ulong high, out ulong low, out uint prefixLength) => throw new NotSupportedException();

        public Status RouteAt(uint index, out ulong networkInterface, out ulong high, out ulong low, out uint prefixLength, out ulong gatewayHigh, out ulong gatewayLow) => throw new NotSupportedException();

        public Status Watch(Notification changed) => throw new NotSupportedException();

        public Status BeginPing(ulong high, ulong low, uint milliseconds, Notification done, out ulong ping) => throw new NotSupportedException();

        public Status EndPing(ulong ping, out PingResult result, out ulong nanoseconds) => throw new NotSupportedException();

        public Status OpenUdp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint socket, out ushort ownPort) => throw new NotSupportedException();

        public Status OpenTcp(ulong high, ulong low, ushort port, Notification changed, out Endpoint socket) => throw new NotSupportedException();

        public Status ListenTcp(ulong high, ulong low, ushort port, Notification arrived, out Endpoint listener, out ushort ownPort) => throw new NotSupportedException();

        public Status ServerAt(ServerKind kind, uint index, out ulong networkInterface, out ulong high, out ulong low) => throw new NotSupportedException();

        public Status BeginLookup(string name, AddressKinds kinds, Notification done, out ulong lookup) => throw new NotSupportedException();

        public Status EndLookup(ulong lookup, out LookupResult result, out byte[] addresses) => throw new NotSupportedException();
    }

    internal sealed class PlayedApps : INativeApi
    {
        public Status UsePicker(Endpoint picker) => throw new NotSupportedException();

        public Status PickFile(PickKind kind, string name, Notification done) => throw new NotSupportedException();

        public Status Picked(out Endpoint session, out string name) => throw new NotSupportedException();

        public Status RunningApp(uint index, out string name)
        {
            name = index == 0 ? "server" : "blocked";
            return index < 2 ? Status.Ok : Status.NotFound;
        }

        public Status DeclaredBy(string name, out AppPermissions declared, out string listening)
        {
            declared = name == "server" ? AppPermissions.Console | AppPermissions.NetworkLocal | AppPermissions.Listen : name == "blocked" ? AppPermissions.NetworkInternet : AppPermissions.None;
            listening = name == "server" ? "local; TCP 80" : name == "blocked" ? "internet" : "";
            return name is "server" or "blocked" or "quiet" ? Status.Ok : Status.NotFound;
        }

        public Status UsePermissions(Endpoint permissions) => throw new NotSupportedException();

        public Status Service(AppPermissions service, out Endpoint endpoint) => throw new NotSupportedException();

        public Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue) => throw new NotSupportedException();

        public Status StartApp(string name, string arguments, Notification ended, out ulong app) => throw new NotSupportedException();

        public Status StartCommand(string name, string text, Notification ended, Endpoint files, out ulong app) => throw new NotSupportedException();

        public Status Handed(out Endpoint files, out string text) => throw new NotSupportedException();

        public Status StartForDebugging(string name, string arguments, out ulong process) => throw new NotSupportedException();

        public Status AppExitStatus(ulong app, out ulong code) => throw new NotSupportedException();

        public Status WhoAmI(out string name) => throw new NotSupportedException();

        public Status UseTerminal(uint number, Endpoint console) => Status.MissingRights;

        public Status UseServices(Endpoint time, Endpoint console) => throw new NotSupportedException();

        public Status UseDisplay(Endpoint display) => throw new NotSupportedException();

        public Status Gui(Notification returned, out Endpoint session) => throw new NotSupportedException();

        public Status ServiceReturned() => throw new NotSupportedException();

        public Status UseFont(FontKind kind, MemoryObject font, uint length) => throw new NotSupportedException();

        public Status Font(FontKind kind, out MemoryObject font, out uint length) => throw new NotSupportedException();

        public Status UseLogAndConfig(Endpoint log, Endpoint config) => throw new NotSupportedException();

        public Status Log(out Endpoint writer) => throw new NotSupportedException();

        public Status Config(out Endpoint section) => throw new NotSupportedException();

        public Status UseFiles(Endpoint files, Endpoint shared) => throw new NotSupportedException();

        public Status Data(out Endpoint session) => throw new NotSupportedException();

        public Status SharedData(FileRights wanted, out Endpoint session, out FileRights allowed) => throw new NotSupportedException();

        public Status UsePackages(Endpoint packages) => throw new NotSupportedException();

        public Status WatchClosing(Notification closing) => throw new NotSupportedException();

        public Status CloseApps() => throw new NotSupportedException();

        public Status UseNetwork(Endpoint network) => throw new NotSupportedException();

        public Status Network(AppAccess wanted, out Endpoint session, out AppAccess allowed) => throw new NotSupportedException();

        public Status AllowListening() => throw new NotSupportedException();
    }
}
