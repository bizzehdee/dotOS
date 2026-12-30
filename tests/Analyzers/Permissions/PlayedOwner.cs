using DotOS.Abi;
using DotOS.ApiNative;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.PermissionsSubsystem;
using DotOS.Sdk.Testing;
using Xunit;

namespace DotOS.Tests.Analyzers.Permissions;

/// <summary>The Permissions subsystem (#213) with a Config, a clock and an owner that the test plays. Its threads are run by the test, one after the other.</summary>
internal sealed class PlayedOwner
{
    private readonly Queue<Action> _threads = new();
    private readonly List<Endpoint> _sections = [];
    private readonly List<Notification> _watchers = [];

    public PlayedOwner() => Restart();

    /// <summary>As ApiNative has it.</summary>
    public IPermissions Asking { get; private set; } = null!;

    /// <summary>As the shell has it.</summary>
    public IPermissions Deciding { get; private set; } = null!;

    /// <summary>What ApiNative knows of it.</summary>
    public AppGrants Grants { get; private set; } = null!;

    /// <summary>Signalled when an app may have lost something.</summary>
    public Notification Changed { get; private set; }

    /// <summary>What is in Config: section/key.</summary>
    public Dictionary<string, string> Stored { get; } = [];

    /// <summary>What was set since Config started, for when it has not read the disk.</summary>
    public HashSet<string> Written { get; } = [];

    public bool IsLoaded { get; set; } = true;

    public bool IsConfigBroken { get; set; }

    /// <summary>In days since 1970; 0 without a clock.</summary>
    public uint Today { get; set; } = 20_000;

    /// <summary>The disk may still come.</summary>
    public bool MayWait { get; set; }

    public List<string> Questions { get; } = [];

    public List<string> Audit { get; } = [];

    public PromptAnswer Answer { get; set; } = PromptAnswer.Yes;

    public Status Answered { get; set; } = Status.Ok;

    public Action WhileAsked { get; set; } = () => { };

    /// <summary>Permissions and ApiNative start again; Config goes on.</summary>
    public void Restart()
    {
        var changed = Notification.Create(out _);
        var decisions = new DecisionFile(new ConfigProxy(HostIpc.Serve(new ConfigDispatcher(new PlayedConfig(this)))), changed);
        var service = new PermissionService(decisions, new PlayedConsole(this), () => Today, () => MayWait, work =>
        {
            _threads.Enqueue(work);
            return true;
        }, Audit.Add);
        var endpoint = HostIpc.Serve(new PermissionsDispatcher(service), IPermissions.ApiNativeBadge);
        Asking = new PermissionsProxy(endpoint);
        Deciding = new PermissionsProxy(HostIpc.WithBadge(endpoint, IPermissions.OwnerBadge));
        Grants = new AppGrants();
        Changed = Notification.Create(out _);
        Assert.Equal(Status.Ok, Grants.Use(Asking, Changed));
        // On the host there are no copies of what is sent, and the one that was is closed by now.
        Assert.Equal(Status.Ok, Asking.Watch(Changed.ForSignalling(out _)));
    }

    /// <summary>Config starts again, and has not read the disk.</summary>
    public void RestartConfig()
    {
        IsLoaded = false;
        Written.Clear();
        _sections.ForEach(HostIpc.Stop);
        _sections.Clear();
    }

    public void RunThreads()
    {
        while (_threads.TryDequeue(out var work))
            work();
    }

    public bool WasChanged() => Changed.Wait(1, out var bits) == Status.Ok && bits != 0;

    private sealed class PlayedConfig(PlayedOwner system) : IConfig
    {
        public Status IsLoaded(out bool isLoaded)
        {
            isLoaded = true;
            return Status.Ok;
        }

        public Status Section(string name, string schema, out Endpoint section)
        {
            Assert.StartsWith("config.", schema);
            if (system.IsConfigBroken)
            {
                section = default;
                return Status.DeviceError;
            }

            section = HostIpc.Serve(new ConfigDispatcher(new PlayedSection(system, name)));
            system._sections.Add(section);
            return Status.Ok;
        }

        public Status Get(string key, out string value) => throw new NotSupportedException();

        public Status Set(string key, string value) => throw new NotSupportedException();

        public Status Watch(Notification ready) => throw new NotSupportedException();

        public Status SetFor(string section, string key, string value) => throw new NotSupportedException();

        public Status GetFor(string section, string key, out string value) => throw new NotSupportedException();

        public Status Finish(Notification done) => throw new NotSupportedException();
    }

    private sealed class PlayedSection(PlayedOwner system, string name) : IConfig
    {
        public Status IsLoaded(out bool isLoaded)
        {
            isLoaded = system.IsLoaded;
            return Status.Ok;
        }

        public Status Section(string other, string schema, out Endpoint section) => throw new NotSupportedException();

        public Status Get(string key, out string value)
        {
            value = system.IsLoaded || system.Written.Contains(name + "/" + key) ? system.Stored.GetValueOrDefault(name + "/" + key, "") : "";
            return system.IsConfigBroken ? Status.DeviceError : Status.Ok;
        }

        public Status Set(string key, string value)
        {
            system.Stored[name + "/" + key] = value;
            system.Written.Add(name + "/" + key);
            return Status.Ok;
        }

        public Status Watch(Notification ready)
        {
            system._watchers.Add(ready.ForSignalling(out _));
            return Status.Ok;
        }

        public Status SetFor(string section, string key, string value) => throw new NotSupportedException();

        public Status GetFor(string section, string key, out string value) => throw new NotSupportedException();

        public Status Finish(Notification done) => throw new NotSupportedException();
    }

    private sealed class PlayedConsole(PlayedOwner system) : IConsole
    {
        public Status Answer(ulong prompt, PromptAnswer answer) => throw new NotSupportedException();

        public Status EndApp(ulong app) => throw new NotSupportedException();

        public Status Type(char character) => throw new NotSupportedException();

        public Status HasScreen(out bool hasScreen) => throw new NotSupportedException();

        public Status UseScreen(Endpoint screen) => throw new NotSupportedException();

        public Status Prompt(string question, out bool yes) => throw new NotSupportedException();

        public Status Ask(string question, out PromptAnswer answer)
        {
            system.Questions.Add(question);
            system.WhileAsked();
            answer = system.Answer;
            return system.Answered;
        }

        public Status Write(string text) => throw new NotSupportedException();

        public Status AttachDevice(Endpoint device) => throw new NotSupportedException();

        public Status Open(Notification ready, out ulong session) => throw new NotSupportedException();

        public Status Read(ulong session, out string line) => throw new NotSupportedException();

        public Status Close(ulong session) => throw new NotSupportedException();
    }
}
