#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ApiNative
{
    /// <summary>One run of an app, as far as the network goes.</summary>
    internal sealed class NetworkRun
    {
        public NetworkRun(ulong app, string name)
        {
            App = app;
            Name = name;
        }

        public ulong App { get; }

        public string Name { get; }

        /// <summary>Its session at Network is there for as long as this. This and the next under the lock of <see cref="AppNetworks"/>.</summary>
        public Notification Life { get; set; }

        /// <summary>How often it ended.</summary>
        public int Ends { get; set; }

        public bool IsOpening { get; set; }

        /// <summary>The owner was asked and said nothing: they are not asked again before it starts anew.</summary>
        public bool IsUnanswered { get; set; }
    }

    /// <summary>
    /// What apps get of the network (#90, #91): what their manifests say, less what the owner took away. The owner's decisions are in Config under
    /// <c>net.&lt;app&gt;</c>, a section that no app gets. When they cannot be read an app gets nothing.
    /// </summary>
    internal sealed class AppNetworks
    {
        private const string Key = "access";
        private const string Schema = "config." + Key + " = string";
        private const int BusyMilliseconds = 200;

        private readonly Func<Action, bool> _startThread;
        private readonly Lock _lock = new Lock();
        private readonly Lock _deciding = new Lock();       // held while a decision is read and another written
        private readonly List<NetworkRun> _runs = new List<NetworkRun>();
        private readonly List<string> _asking = new List<string>();
        private readonly Dictionary<string, IConfig> _sections = new Dictionary<string, IConfig>();
        private readonly Dictionary<string, string> _known = new Dictionary<string, string>();
        private INetwork? _network;
        private IConsole? _prompt;
        private IConfig? _config;
        private Notification _changed;

        /// <param name="startThread">Runs something beside this; false when it cannot.</param>
        public AppNetworks(Func<Action, bool> startThread) => _startThread = startThread;

        /// <summary>Once: Network, and Console with the prompt role. False when it was done already.</summary>
        public bool Use(INetwork network, IConsole prompt)
        {
            _lock.Enter();
            var isFirst = _network == null;
            if (isFirst)
            {
                _prompt = prompt;
                _network = network;
            }

            _lock.Exit();
            return isFirst;
        }

        /// <summary>Config with the app delegator's bit, before any app asks.</summary>
        public void UseConfig(IConfig config)
        {
            _changed = Notification.Create(out var status);
            _config = config;
            // Without this what is read from the disk later would not reach the apps that run by then.
            if (status == Status.Ok)
                _startThread(Follow);
        }

        /// <summary>A session for the app. <see cref="Status.NotFound"/> when its manifest does not have the network, <see cref="Status.MissingRights"/> when the owner took it away.</summary>
        public Status Open(NetworkRun run, AppManifest manifest, out Endpoint session)
        {
            session = default;
            if (manifest.Network == AppAccess.None || _network == null)
                return Status.NotFound;
            _lock.Enter();
            var isBusy = run.IsOpening;
            run.IsOpening = true;
            var ends = run.Ends;
            var life = run.Life;
            _lock.Exit();
            // One call for each app at a time: Network may be starting again.
            if (isBusy)
                return Status.WouldBlock;

            var status = Status.Ok;
            if (!life.IsValid)
                life = Notification.Create(out status);
            if (status == Status.Ok)
                status = Give(run, manifest, life, out session);

            _lock.Enter();
            // It may have ended meanwhile, and nobody closed this for it.
            var isOver = run.Ends != ends;
            if (!isOver)
                run.Life = life;
            if (!isOver && !_runs.Contains(run))
                _runs.Add(run);
            run.IsOpening = false;
            _lock.Exit();
            if (isOver && life.IsValid)
                life.Close();
            // Whoever blocked it before it was in the list did not find it there.
            if (status == Status.Ok && Decision(run.Name, manifest) == NetworkDecision.Blocked)
            {
                _network.EndApp(run.App);
                session.Close();
                session = default;
                return Status.MissingRights;
            }

            return status;
        }

        /// <summary>
        /// Whether the app may let others begin. <see cref="Status.WouldBlock"/> while the owner is asked. With <see cref="Status.Ok"/> its session
        /// allows it.
        /// </summary>
        public Status AllowListening(NetworkRun run, AppManifest manifest)
        {
            if (manifest.Ports.Length == 0)
                return Status.MissingRights;
            var decision = Decision(run.Name, manifest);
            if (decision == NetworkDecision.Blocked)
                return Status.MissingRights;
            if (!NetworkAnswer.NeedsAnswer(manifest) || decision == NetworkDecision.MayListen)
                return Renew(run, manifest);
            if (decision == NetworkDecision.MayNotListen || _prompt == null)
                return Status.MissingRights;
            _lock.Enter();
            var isAsking = _asking.Contains(run.Name);
            var isUnanswered = run.IsUnanswered;
            if (!isAsking && !isUnanswered)
                _asking.Add(run.Name);
            _lock.Exit();
            if (isAsking || isUnanswered)
                return isAsking ? Status.WouldBlock : Status.MissingRights;
            // On a thread of its own: the owner may take two minutes.
            if (_startThread(() => Ask(run, manifest)))
                return Status.WouldBlock;
            StopAsking(run.Name);
            return Status.QuotaExceeded;
        }

        /// <summary>The app ended; it may start again.</summary>
        public void End(NetworkRun run)
        {
            _lock.Enter();
            run.Ends++;
            run.IsUnanswered = false;
            var life = run.Life;
            run.Life = default;
            _runs.Remove(run);
            _lock.Exit();
            if (life.IsValid)
                life.Close();
        }

        public NetworkDecision Decision(string name, AppManifest manifest)
        {
            _deciding.Enter();
            var status = Load(name, out var stored);
            _deciding.Exit();
            return status == Status.Ok ? NetworkAnswer.Read(stored, manifest) : NetworkDecision.Blocked;
        }

        /// <summary>Takes the network from an app at once and for good, or gives it back and forgets what the owner said about listening.</summary>
        public Status SetBlocked(string name, bool isBlocked)
        {
            _deciding.Enter();
            var status = Store(name, isBlocked ? NetworkAnswer.Blocked : string.Empty);
            _deciding.Exit();
            // Also when it could not be stored: it is known here.
            EndRuns(name);
            return status;
        }

        // Its sockets go too. What it may have now it gets when it asks again.
        private void EndRuns(string name)
        {
            _lock.Enter();
            var runs = new List<NetworkRun>();
            foreach (var run in _runs)
            {
                if (run.Name != name)
                    continue;
                run.IsUnanswered = false;
                runs.Add(run);
            }

            _lock.Exit();
            foreach (var run in runs)
                _network?.EndApp(run.App);
        }

        private void Ask(NetworkRun run, AppManifest manifest)
        {
            var status = _prompt!.Prompt(NetworkAnswer.Question(run.Name, manifest), out var yes);
            // Somebody else's question is there.
            if (status == Status.WouldBlock)
                Thread.Sleep(BusyMilliseconds);
            if (status == Status.Ok)
            {
                _deciding.Enter();
                // It may have been blocked while the question was there.
                if (Load(run.Name, out var stored) == Status.Ok && NetworkAnswer.Read(stored, manifest) == NetworkDecision.None)
                    Store(run.Name, NetworkAnswer.For(yes, manifest));
                _deciding.Exit();
            }

            _lock.Enter();
            run.IsUnanswered |= status != Status.Ok && status != Status.WouldBlock;
            _lock.Exit();
            StopAsking(run.Name);
        }

        // The session that the app has may be from before it was allowed to listen.
        private Status Renew(NetworkRun run, AppManifest manifest)
        {
            _lock.Enter();
            var life = run.Life;
            _lock.Exit();
            if (!life.IsValid)
                return Status.PeerDied;
            var status = Give(run, manifest, life, out var session);
            if (status == Status.Ok)
                session.Close();                            // a second capability to the same
            return status;
        }

        private void StopAsking(string name)
        {
            _lock.Enter();
            _asking.Remove(name);
            _lock.Exit();
        }

        private Status Give(NetworkRun run, AppManifest manifest, Notification life, out Endpoint session)
        {
            session = default;
            var access = NetworkAnswer.Access(manifest, Decision(run.Name, manifest));
            if (access == AppAccess.None)
                return Status.MissingRights;
            var signaller = life.ForSignalling(out var status);
            if (status != Status.Ok)
                return status;
            status = _network!.OpenForApp(run.App, access, manifest.Ports, signaller, out session);
            signaller.Close();
            return status;
        }

        // What Config has read from the disk by now may block an app that has the network already.
        private void Follow()
        {
            while (_changed.Wait(out _) == Status.Ok)
            {
                _lock.Enter();
                var names = new List<string>();
                foreach (var run in _runs)
                    names.Add(run.Name);
                _lock.Exit();
                foreach (var name in names)
                {
                    _deciding.Enter();
                    var isBlocked = Load(name, out var stored) != Status.Ok || stored == NetworkAnswer.Blocked;
                    _deciding.Exit();
                    if (isBlocked)
                        EndRuns(name);
                }
            }
        }

        // The next three with the lock for it held.
        private Status Load(string name, out string stored)
        {
            stored = string.Empty;
            var status = Do(name, (IConfig section, out string value) => section.Get(Key, out value), out stored);
            if (status != Status.Ok)
                return status;
            // A Config that was started again may not have read the disk yet.
            if (stored.Length == 0 && _known.TryGetValue(name, out var known))
                stored = known;
            else
                _known[name] = stored;
            return status;
        }

        private Status Store(string name, string value)
        {
            _known[name] = value;
            return Do(name, (IConfig section, out string stored) =>
            {
                stored = value;
                return section.Set(Key, value);
            }, out _);
        }

        // With the section made when it is needed, or anew when Config was started again.
        private Status Do(string name, SectionCall call, out string value)
        {
            value = string.Empty;
            if (_config == null)
                return Status.NotFound;
            for (var tries = 0; ; tries++)
            {
                if (!_sections.TryGetValue(name, out var section))
                {
                    var made = _config.Section("net." + name, Schema, out var endpoint);
                    if (made != Status.Ok)
                        return made;
                    section = new ConfigProxy(endpoint);
                    _sections[name] = section;
                    var signaller = _changed.ForSignalling(out var status);
                    if (status == Status.Ok)
                    {
                        section.Watch(signaller);
                        signaller.Close();
                    }
                }

                var result = call(section, out value);
                if ((result != Status.PeerDied && result != Status.MissingRights) || tries != 0)
                    return result;
                _sections.Remove(name);
            }
        }

        private delegate Status SectionCall(IConfig section, out string value);
    }
}
