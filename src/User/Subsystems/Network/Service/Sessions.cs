#nullable enable
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.NetworkSubsystem
{
    /// <summary>A capability to an endpoint, by whose badge its caller is known.</summary>
    internal delegate Endpoint MintCapability(ulong badge, out Status status);

    /// <summary>What a program holds at the Network subsystem.</summary>
    internal interface ISession
    {
        /// <summary>The program's; when it is gone so is the program, or it wants no more.</summary>
        Notification Signal { get; set; }

        /// <summary>The app it counts for (#90); null for a program of the system, which may do everything.</summary>
        NetworkApp? App { get; }

        /// <summary>With the lock held.</summary>
        /// <param name="isTakenAway">The program did not want it: nothing more goes out.</param>
        void End(bool isTakenAway);
    }

    /// <summary>
    /// The sessions of one kind (#88), on an endpoint of their own: each caller's badge names its session. The endpoint goes with this process, so
    /// a session of an earlier Network subsystem reaches nobody. The caller holds the lock around the stack.
    /// </summary>
    internal sealed class Sessions<T>
        where T : class, ISession
    {
        private const ulong SweepNanoseconds = 5 * StackState.Second;

        private readonly int _most;
        private readonly int _mostOfOneApp;
        private readonly MintCapability _mint;
        private readonly Dictionary<ulong, T> _sessions = new Dictionary<ulong, T>();
        private ulong _last;
        private ulong _sweepsAt;

        /// <param name="most">Each takes a capability, and without any left what the cards bring could not be taken.</param>
        public Sessions(int most, int mostOfOneApp, MintCapability mint)
        {
            _most = most;
            _mostOfOneApp = mostOfOneApp;
            _mint = mint;
        }

        /// <summary>Its capability, which is the caller's; when there is none the session was not added.</summary>
        public Status TryAdd(T session, out Endpoint capability)
        {
            capability = default;
            if (_sessions.Count == _most || (session.App != null && CountOf(session.App) == _mostOfOneApp))
                return Status.QuotaExceeded;
            capability = _mint(++_last, out var status);
            if (status == Status.Ok)
                _sessions.Add(_last, session);
            return status;
        }

        /// <summary>That of whoever calls.</summary>
        public Status Find(out T? session) => _sessions.TryGetValue(IpcServer.CallerBadge, out session) ? Status.Ok : Status.PeerDied;

        /// <summary>Another notification for that of whoever calls, which has it from now on (#251); when there is none it is closed.</summary>
        public Status Watch(Notification changed)
        {
            var status = Find(out var session);
            if (session == null)
            {
                changed.Close();
                return status;
            }

            session.Signal.Close();
            session.Signal = changed;
            return status;
        }

        /// <summary>Ends that of whoever calls.</summary>
        public Status Close()
        {
            var status = Find(out _);
            if (status == Status.Ok)
                Remove(IpcServer.CallerBadge);
            return status;
        }

        /// <summary>Now and then ends those whose owners are gone.</summary>
        public void SweepSometimes(ulong now)
        {
            if (now < _sweepsAt)
                return;
            _sweepsAt = now + SweepNanoseconds;
            var gone = new List<ulong>();
            foreach (var each in _sessions)
            {
                if (each.Value.Signal.Signal(0) != Status.Ok)
                    gone.Add(each.Key);
            }

            foreach (var badge in gone)
                Remove(badge);
        }

        /// <summary>Ends all that an app has.</summary>
        public void CloseAllOf(NetworkApp app)
        {
            var all = new List<ulong>();
            foreach (var each in _sessions)
            {
                if (each.Value.App != app)
                    continue;
                all.Add(each.Key);
                each.Value.Signal.Signal(INetwork.SignalBit);
            }

            foreach (var badge in all)
                Remove(badge, isTakenAway: true);
        }

        private int CountOf(NetworkApp app)
        {
            var count = 0;
            foreach (var each in _sessions)
                count += each.Value.App == app ? 1 : 0;
            return count;
        }

        private void Remove(ulong badge, bool isTakenAway = false)
        {
            var session = _sessions[badge];
            _sessions.Remove(badge);
            session.End(isTakenAway);
            session.Signal.Close();
        }
    }
}
