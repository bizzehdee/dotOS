using DotOS.Abi;
using DotOS.ApiNative;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Sdk.Testing;
using DotOS.ShellSubsystem;
using Xunit;

namespace DotOS.Tests.Analyzers;

/// <summary>What ApiNative gives apps of the network (#91), and what the owner decides about it. Threads are run by the test, one after the other.</summary>
public sealed class AppNetworksTests
{
    private const string Server = "network = machine, local\nlisten = tcp/80";
    private const AppAccess Reaches = AppAccess.Machine | AppAccess.Local;

    private readonly PlayedSystem _system = new();

    [Fact]
    public void WithoutAManifestThatSaysSoThereIsNone()
    {
        Assert.Equal(Status.NotFound, _system.Networks.Open(Run(1), Parse("services = time"), out _));
        Assert.Empty(_system.Given);
        Assert.Equal(Status.NotFound, new AppNetworks(_ => true).Open(Run(1), Parse(Server), out _));
    }

    [Fact]
    public void TheOwnerIsAskedOnceAndTheAnswerStays()
    {
        var run = Open(1, Server);
        Assert.Equal((1UL, Reaches), _system.Given.Single());
        Assert.Equal(Status.WouldBlock, Allow(run));
        Assert.Equal(Status.WouldBlock, Allow(run));                                 // no second question
        _system.Answer = Status.Ok;
        _system.Yes = true;
        _system.RunThreads();
        Assert.Equal(["May machines on the local network connect to the app app, at TCP 80?"], _system.Questions);
        Assert.Equal(Status.Ok, Allow(run));
        Assert.Equal((1UL, Reaches | AppAccess.Listen), _system.Given[^1]);

        // The next time, also with another ApiNative.
        _system.Networks.End(run);
        _system.Restart();
        run = Open(2, Server);
        Assert.Equal((2UL, Reaches | AppAccess.Listen), _system.Given[^1]);
        Assert.Equal(Status.Ok, Allow(run));
        Assert.Single(_system.Questions);

        // A new version wants another port.
        run = Open(3, "network = machine, local\nlisten = tcp/80, tcp/81");
        Assert.Equal((3UL, Reaches), _system.Given[^1]);
        Assert.Equal(Status.WouldBlock, Allow(run, "network = machine, local\nlisten = tcp/80, tcp/81"));
        _system.RunThreads();
        Assert.Equal(2, _system.Questions.Count);
    }

    [Fact]
    public void ANoStaysButNoAnswerIsAskedAgainWithTheNextStart()
    {
        var run = Open(1, Server);
        _system.Answer = Status.TimedOut;
        Assert.Equal(Status.WouldBlock, Allow(run));
        _system.RunThreads();
        Assert.Equal(Status.MissingRights, Allow(run));
        Assert.Equal(Status.MissingRights, Allow(run));
        Assert.Single(_system.Questions);
        _system.Networks.End(run);
        Open(run, Server);
        _system.Answer = Status.Ok;
        Assert.Equal(Status.WouldBlock, Allow(run));
        _system.RunThreads();
        Assert.Equal(Status.MissingRights, Allow(run));
        _system.Networks.End(run);
        Open(run, Server);
        Assert.Equal(Status.MissingRights, Allow(run));
        Assert.Equal(2, _system.Questions.Count);
        Assert.All(_system.Given, given => Assert.Equal(Reaches, given.Access));

        // Until the owner wants to be asked again.
        Assert.Equal(Status.Ok, _system.Networks.SetBlocked("app", false));
        Open(run, Server);
        Assert.Equal(Status.WouldBlock, Allow(run));
    }

    [Fact]
    public void ProgramsOfThisMachineNeedNoQuestion()
    {
        var run = Open(1, "network = machine\nlisten = tcp/80");
        Assert.Equal((1UL, AppAccess.Machine | AppAccess.Listen), _system.Given.Single());
        Assert.Equal(Status.Ok, Allow(run, "network = machine\nlisten = tcp/80"));
        Assert.Equal(Status.MissingRights, Allow(run, "network = machine"));         // no port
        Assert.Empty(_system.Questions);
    }

    [Fact]
    public void ABlockedAppLosesTheNetworkAtOnceAndForGood()
    {
        var run = Open(1, Server);
        Open(2, Server, "other");
        Assert.Equal(Status.Ok, _system.Networks.SetBlocked("app", true));
        Assert.Equal([1UL], _system.Ended);
        Assert.Equal(Status.MissingRights, _system.Networks.Open(run, Parse(Server), out _));
        Assert.Equal(Status.MissingRights, Allow(run));
        _system.Restart();
        Assert.Equal(Status.MissingRights, _system.Networks.Open(run, Parse(Server), out _));
        Assert.Equal(Status.Ok, _system.Networks.SetBlocked("app", false));
        Open(run, Server);
        Assert.Empty(_system.Questions);
    }

    [Fact]
    public void AYesToAnOldQuestionDoesNotUnblock()
    {
        var run = Open(1, Server);
        Assert.Equal(Status.WouldBlock, Allow(run));
        _system.Answer = Status.Ok;
        _system.Yes = true;
        _system.WhileAsked = () => _system.Networks.SetBlocked("app", true);
        _system.RunThreads();
        Assert.Equal(NetworkDecision.Blocked, _system.Networks.Decision("app", Parse(Server)));
        Assert.Equal(Status.MissingRights, _system.Networks.Open(run, Parse(Server), out _));
    }

    [Fact]
    public void WhenTheDecisionCannotBeReadThereIsNoNetwork()
    {
        _system.IsConfigBroken = true;
        Assert.Equal(Status.MissingRights, _system.Networks.Open(Run(1), Parse(Server), out _));
        Assert.Empty(_system.Given);
    }

    [Fact]
    public void AConfigThatForgotDoesNotUnblock()
    {
        Assert.Equal(Status.Ok, _system.Networks.SetBlocked("app", true));
        _system.Stored.Clear();
        _system.RestartConfig();                                                     // it has not read the disk yet
        Assert.Equal(Status.MissingRights, _system.Networks.Open(Run(1), Parse(Server), out _));
    }

    [Fact]
    public void WhatIsReadFromTheDiskLaterCountsForAppsThatRun()
    {
        using var stop = new CancellationTokenSource();
        Open(1, Server);
        _system.Stored["net.app"] = "blocked";
        new Thread(() => _system.Follow()) { IsBackground = true }.Start();
        _system.TellWatchers();
        Assert.True(SpinWait.SpinUntil(() => { lock (_system.Ended) return _system.Ended.Count == 1; }, 10_000));
    }

    [Fact]
    public void TheShellShowsAndBlocksApps()
    {
        var lines = new List<string>();
        var apps = new PlayedApps();
        var commands = new NetworkCommands(null, apps, index => index == 0 ? "quiet" : index == 1 ? "server" : null, lines.Add);
        commands.Run(["net", "apps"]);
        Assert.Equal(["server: local; TCP 80, which was allowed", "blocked: internet, but it is blocked"], lines);
        lines.Clear();
        commands.Run(["net", "block", "server"]);
        commands.Run(["net", "unblock", "server"]);
        commands.Run(["net", "block", "../x"]);
        commands.Run(["net", "block"]);
        Assert.Equal([("server", true), ("server", false)], apps.Set);
        Assert.Equal("server has no network any more", lines[0]);
        Assert.Contains("has to ask again", lines[1]);
        Assert.Equal("../x is no name of an app", lines[2]);
        Assert.StartsWith("usage: ", lines[3]);
    }

    private static NetworkRun Run(ulong app, string name = "app") => new(app, name);

    private NetworkRun Open(ulong app, string manifest, string name = "app")
    {
        var run = Run(app, name);
        Open(run, manifest);
        return run;
    }

    private void Open(NetworkRun run, string manifest) => Assert.Equal(Status.Ok, _system.Networks.Open(run, Parse(manifest), out _));

    private Status Allow(NetworkRun run, string manifest = Server) => _system.Networks.AllowListening(run, Parse(manifest));

    private static AppManifest Parse(string text)
    {
        Assert.True(AppManifest.TryParse(text, out var manifest, out var error), error);
        return manifest;
    }

    private sealed class PlayedSystem
    {
        private readonly Queue<Action> _threads = new();
        private readonly List<Notification> _watchers = [];
        private Endpoint _config;

        public PlayedSystem() => Restart();

        public AppNetworks Networks { get; private set; } = null!;

        public Dictionary<string, string> Stored { get; } = [];

        public List<(ulong App, AppAccess Access)> Given { get; } = [];

        public List<ulong> Ended { get; } = [];

        public List<string> Questions { get; } = [];

        public Status Answer { get; set; } = Status.Ok;

        public bool Yes { get; set; }

        public Action WhileAsked { get; set; } = () => { };

        public bool IsConfigBroken { get; set; }

        public Action Follow { get; private set; } = () => { };

        public void Restart()
        {
            Networks = new AppNetworks(work =>
            {
                _threads.Enqueue(work);
                return true;
            });
            Networks.UseConfig(new ConfigProxy(HostIpc.Serve(new ConfigDispatcher(new PlayedConfig(this)))));
            Follow = _threads.Dequeue();
            Assert.True(Networks.Use(new PlayedNetwork(this), new PlayedConsole(this)));
        }

        public void RestartConfig() => HostIpc.Stop(_config);

        public void RunThreads()
        {
            while (_threads.TryDequeue(out var work))
                work();
        }

        public void TellWatchers() => _watchers.ForEach(watcher => watcher.Signal(1));

        private sealed class PlayedConfig(PlayedSystem system) : IConfig
        {
            public Status IsLoaded(out bool isLoaded)
            {
                isLoaded = true;
                return Status.Ok;
            }

            public Status Section(string name, string schema, out Endpoint section)
            {
                Assert.Equal("config.access = string", schema);
                section = system._config = HostIpc.Serve(new ConfigDispatcher(new PlayedSection(system, name)));
                return Status.Ok;
            }

            public Status Get(string key, out string value) => throw new NotSupportedException();

            public Status Set(string key, string value) => throw new NotSupportedException();

            public Status Watch(Notification ready) => throw new NotSupportedException();

            public Status SetFor(string section, string key, string value) => throw new NotSupportedException();

            public Status Finish(Notification done) => throw new NotSupportedException();
        }

        private sealed class PlayedSection(PlayedSystem system, string name) : IConfig
        {
            public Status IsLoaded(out bool isLoaded)
            {
                isLoaded = true;
                return Status.Ok;
            }

            public Status Section(string other, string schema, out Endpoint section) => throw new NotSupportedException();

            public Status Get(string key, out string value)
            {
                value = system.Stored.GetValueOrDefault(name, "");
                return system.IsConfigBroken ? Status.DeviceError : Status.Ok;
            }

            public Status Set(string key, string value)
            {
                system.Stored[name] = value;
                return Status.Ok;
            }

            public Status Watch(Notification ready)
            {
                system._watchers.Add(ready.ForSignalling(out _));
                return Status.Ok;
            }

            public Status SetFor(string section, string key, string value) => throw new NotSupportedException();

            public Status Finish(Notification done) => throw new NotSupportedException();
        }

        private sealed class PlayedNetwork(PlayedSystem system) : INetwork
        {
            public Status OpenForApp(ulong app, AppAccess access, ReadOnlySpan<byte> ports, Notification life, out Endpoint session)
            {
                system.Given.Add((app, access));
                session = new Endpoint(0x77);
                return Status.Ok;
            }

            public Status EndApp(ulong app)
            {
                lock (system.Ended)
                    system.Ended.Add(app);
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

        private sealed class PlayedConsole(PlayedSystem system) : IConsole
        {
            public Status Answer(ulong prompt, bool yes) => Status.NotImplemented;

            public Status Type(char character) => throw new NotSupportedException();

            public Status HasScreen(out bool hasScreen) => throw new NotSupportedException();

            public Status UseScreen(Endpoint screen) => throw new NotSupportedException();

            public Status Prompt(string question, out bool yes)
            {
                system.Questions.Add(question);
                system.WhileAsked();
                yes = system.Yes;
                return system.Answer;
            }

            public Status Write(string text) => throw new NotSupportedException();

            public Status AttachDevice(Endpoint device) => throw new NotSupportedException();

            public Status Open(Notification ready, out ulong session) => throw new NotSupportedException();

            public Status Read(ulong session, out string line) => throw new NotSupportedException();

            public Status Close(ulong session) => throw new NotSupportedException();
        }
    }

    private sealed class PlayedApps : INativeApi
    {
        public List<(string Name, bool IsBlocked)> Set { get; } = [];

        public Status RunningApp(uint index, out string name)
        {
            name = index == 0 ? "server" : "blocked";
            return index < 2 ? Status.Ok : Status.NotFound;
        }

        public Status NetworkOf(string name, out string declared, out NetworkDecision decision)
        {
            declared = name == "server" ? "local; TCP 80" : name == "blocked" ? "internet" : "";
            decision = name == "server" ? NetworkDecision.MayListen : name == "blocked" ? NetworkDecision.Blocked : NetworkDecision.None;
            return Status.Ok;
        }

        public Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue) => throw new NotSupportedException();

        public Status SetNetworkBlocked(string name, bool isBlocked)
        {
            if (name.Contains('/'))
                return Status.InvalidArgument;
            Set.Add((name, isBlocked));
            return Status.Ok;
        }

        public Status StartApp(string name, string arguments, Notification ended, out ulong app) => throw new NotSupportedException();

        public Status AppExitStatus(ulong app, out ulong code) => throw new NotSupportedException();

        public Status WhoAmI(out string name) => throw new NotSupportedException();

        public Status UseServices(Endpoint time, Endpoint console) => throw new NotSupportedException();

        public Status UseDisplay(Endpoint display) => throw new NotSupportedException();

        public Status Windows(out Endpoint session) => throw new NotSupportedException();

        public Status UseFont(FontKind kind, MemoryObject font, uint length) => throw new NotSupportedException();

        public Status Font(FontKind kind, out MemoryObject font, out uint length) => throw new NotSupportedException();

        public Status UseLogAndConfig(Endpoint log, Endpoint config) => throw new NotSupportedException();

        public Status Log(out Endpoint writer) => throw new NotSupportedException();

        public Status Config(out Endpoint section) => throw new NotSupportedException();

        public Status UseFiles(Endpoint files) => throw new NotSupportedException();

        public Status Data(out Endpoint session) => throw new NotSupportedException();

        public Status UsePackages(Endpoint packages) => throw new NotSupportedException();

        public Status WatchClosing(Notification closing) => throw new NotSupportedException();

        public Status CloseApps() => throw new NotSupportedException();

        public Status UseNetwork(Endpoint network, Endpoint prompt) => throw new NotSupportedException();

        public Status Network(out Endpoint session) => throw new NotSupportedException();

        public Status AllowListening() => throw new NotSupportedException();
    }
}
