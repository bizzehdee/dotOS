using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.ConsoleSubsystem
{
    /// <summary>
    /// <see cref="IConsole"/> (#56). Writes go to every attached device, or through <c>DebugPrint</c> while none is attached
    /// (it reaches the serial line). A thread reads Input's events for Console's subscription: each key's character goes to
    /// the foreground session's <see cref="LineEditor"/>, and is echoed to the attached devices; a finished line joins the
    /// session's queue and its ready notification is signalled. A session answers only the badge that opened it.
    /// </summary>
    internal sealed class ConsoleService : IConsole
    {
        private const int MaxDevices = 4;
        private const int MaxSessions = 8;
        private const int MaxLines = 16;
        private const int SlotBits = 16;
        private const ulong ReadyBit = 1;

        private static Lock s_lock;

        private readonly ConsoleDeviceProxy[] _devices = new ConsoleDeviceProxy[MaxDevices];
        private readonly Session[] _sessions = new Session[MaxSessions];
        private ulong _generation;
        private ulong _order;

        /// <summary>
        /// Starts reading <paramref name="input"/>'s events, Console's own subscription (Subscriber role); false when the
        /// subscription cannot be made.
        /// </summary>
        public bool TryFollow(InputProxy input)
        {
            var ready = Notification.Create(out var status);
            if (status != Status.Ok)
                return false;
            var signaller = ready.ForSignalling(out status);
            ulong subscription = 0;
            if (status == Status.Ok)
                status = input.Subscribe(signaller, out subscription);
            if (status != Status.Ok)
            {
                ready.Close();
                return false;
            }

            Thread.Start(() => Read(input, ready, subscription));
            return true;
        }

        public Status Write(string text)
        {
            s_lock.Enter();
            var devices = Snapshot();
            s_lock.Exit();
            if (devices == 0)
            {
                Debug.Print(text);
                return Status.Ok;
            }

            WriteToDevices(text);
            return Status.Ok;
        }

        public Status AttachDevice(Endpoint device)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin))
            {
                device.Close();
                return Status.MissingRights;
            }

            s_lock.Enter();
            var slot = -1;
            for (var i = 0; i < MaxDevices && slot < 0; i++)
            {
                if (_devices[i] == null)
                    slot = i;
            }

            if (slot >= 0)
                _devices[slot] = new ConsoleDeviceProxy(device);
            s_lock.Exit();
            if (slot >= 0)
                return Status.Ok;
            device.Close();
            return Status.QuotaExceeded;
        }

        public Status Open(Notification ready, out ulong session)
        {
            session = 0;
            s_lock.Enter();
            var slot = -1;
            for (var i = 0; i < MaxSessions && slot < 0; i++)
            {
                if (_sessions[i] == null)
                    slot = i;
            }

            if (slot >= 0)
            {
                _generation++;
                _order++;
                session = (_generation << SlotBits) | (uint)(slot + 1);
                _sessions[slot] = new Session(session, IpcServer.CallerBadge, ready, _order);
            }

            s_lock.Exit();
            if (slot >= 0)
                return Status.Ok;
            ready.Close();
            return Status.QuotaExceeded;
        }

        public Status Read(ulong session, out string line)
        {
            line = string.Empty;
            s_lock.Enter();
            var found = Find(session);
            var status = found == null ? Status.InvalidArgument : found.TryTake(out line) ? Status.Ok : Status.WouldBlock;
            s_lock.Exit();
            return status;
        }

        public Status Close(ulong session)
        {
            s_lock.Enter();
            var found = Find(session);
            if (found != null)
                _sessions[(int)(session & ((1UL << SlotBits) - 1)) - 1] = null;
            s_lock.Exit();
            if (found == null)
                return Status.InvalidArgument;
            found.Ready.Close();
            return Status.Ok;
        }

        // Console's reader: each key's character to the foreground session. It looks every second even when not signalled:
        // a restarted Input (#58) has forgotten the subscription, which Next then calls unknown (or a call the old Input
        // had taken ends with PeerDied), and Console subscribes again on the same endpoint.
        private void Read(InputProxy input, Notification ready, ulong subscription)
        {
            while (true)
            {
                var waited = ready.Wait(ResubscribeCheckNanoseconds, out _);
                if (waited != Status.Ok && waited != Status.TimedOut)
                    return;
                Status status;
                while ((status = input.Next(subscription, out var kind, out _, out _, out var character, out _, out _, out _)) == Status.Ok)
                {
                    if ((kind == InputEventKind.KeyDown || kind == InputEventKind.KeyRepeat) && character != '\0')
                        Typed(character);
                }

                if (status == Status.WouldBlock)
                    continue;
                if (status != Status.InvalidArgument && status != Status.PeerDied)
                    return;
                var signaller = ready.ForSignalling(out var made);
                if (made != Status.Ok || input.Subscribe(signaller, out subscription) != Status.Ok)
                    continue;
                Debug.Print("console: subscribed to Input again");
            }
        }

        private const ulong ResubscribeCheckNanoseconds = 1_000_000_000;

        private void Typed(char character)
        {
            s_lock.Enter();
            var foreground = Foreground();
            var line = foreground?.Editor.Feed(character);
            if (line != null)
                foreground.Add(line);
            var devices = Snapshot();
            s_lock.Exit();
            if (line != null)
                foreground.Ready.Signal(ReadyBit);
            if (devices != 0 && foreground != null)
                WriteToDevices(character == '\b' ? "\b \b" : character.ToString());
        }

        private void WriteToDevices(string text)
        {
            for (var i = 0; i < MaxDevices; i++)
            {
                s_lock.Enter();
                var device = _devices[i];
                s_lock.Exit();
                if (device != null && device.Write(text) != Status.Ok)
                {
                    s_lock.Enter();
                    if (_devices[i] == device)
                        _devices[i] = null;    // gone: it stops getting text
                    s_lock.Exit();
                }
            }
        }

        // Under the lock: how many devices are attached.
        private int Snapshot()
        {
            var count = 0;
            for (var i = 0; i < MaxDevices; i++)
            {
                if (_devices[i] != null)
                    count++;
            }

            return count;
        }

        // Under the lock: the session opened last.
        private Session Foreground()
        {
            Session newest = null;
            for (var i = 0; i < MaxSessions; i++)
            {
                if (_sessions[i] != null && (newest == null || _sessions[i].Order > newest.Order))
                    newest = _sessions[i];
            }

            return newest;
        }

        // Under the lock: the session `id` names, if the caller opened it.
        private Session Find(ulong id)
        {
            var slot = (long)(id & ((1UL << SlotBits) - 1)) - 1;
            if (slot < 0 || slot >= MaxSessions)
                return null;
            var session = _sessions[slot];
            return session != null && session.Id == id && session.Owner == IpcServer.CallerBadge ? session : null;
        }

        private sealed class Session
        {
            private readonly string[] _lines = new string[MaxLines];
            private int _head;
            private int _count;

            public Session(ulong id, ulong owner, Notification ready, ulong order)
            {
                Id = id;
                Owner = owner;
                Ready = ready;
                Order = order;
            }

            public ulong Id { get; }

            public ulong Owner { get; }

            public Notification Ready { get; }

            public ulong Order { get; }

            public LineEditor Editor { get; } = new LineEditor();

            // A full queue drops its oldest line.
            public void Add(string line)
            {
                if (_count == MaxLines)
                {
                    _head = (_head + 1) % MaxLines;
                    _count--;
                }

                _lines[(_head + _count) % MaxLines] = line;
                _count++;
            }

            public bool TryTake(out string line)
            {
                line = string.Empty;
                if (_count == 0)
                    return false;
                line = _lines[_head];
                _lines[_head] = null;
                _head = (_head + 1) % MaxLines;
                _count--;
                return true;
            }
        }
    }
}
