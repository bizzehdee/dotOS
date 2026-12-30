using System;
using DotOS.Abi;
using DotOS.Hardware;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.ConsoleSubsystem
{
    /// <summary>
    /// <see cref="IConsole"/> (#56). Writes go to every attached device, or through <c>DebugPrint</c> while none is attached
    /// (it reaches the serial line). A thread reads Input's events for Console's subscription: each key's character goes to
    /// the foreground session's <see cref="LineEditor"/>, and is echoed to the attached devices; a finished line joins the
    /// session's queue and its ready notification is signalled. A session answers only the badge that opened it. Since #60 it
    /// draws the trusted prompt: ordinary writes lose the prompt's marker and are held back while a prompt is up, and keys
    /// reach only the prompt then.
    /// </summary>
    internal sealed class ConsoleService : IConsole
    {
        private const int MaxDevices = 4;
        private const int MaxSessions = 8;
        private const int MaxLines = 16;
        private const int SlotBits = 16;
        private const ulong ReadyBit = 1;

        private const int MaxHeldCharacters = 64 * 1024;       // during a prompt
        private const int PieceCharacters = 256;               // of the recent text in one message

        private static Lock s_lock;
        private static Lock s_output;       // taken before the other

        private readonly ConsoleDeviceProxy[] _devices = new ConsoleDeviceProxy[MaxDevices];
        private readonly Session[] _sessions = new Session[MaxSessions];
        private const ulong PromptTimeoutNanoseconds = 120_000_000_000;

        private readonly LogProxy _log;
        private readonly SerialConsole _serial;
        private const int SerialReadBytes = 64;
        private readonly System.Collections.Generic.List<string> _held = new System.Collections.Generic.List<string>();
        private readonly RecentText _recent = new RecentText();
        private int _heldCharacters;
        private ConsoleScreenProxy _screen;
        private Endpoint _screenEndpoint;
        private ulong _generation;
        private ulong _order;
        private volatile bool _prompting;
        private volatile bool _answered;
        private ulong _prompt = Clock.MonotonicNanoseconds;        // the number of the one that is up; not one that an earlier Console gave
        private string _question = string.Empty;
        private bool _canBeOnce;
        private char _pending;

        /// <param name="log">Console's Log writer, with the audit flag, for the prompt's questions and answers; null without one.</param>
        /// <param name="serial">The kernel's serial port (#149), written to like a device and typed on; invalid in a test boot.</param>
        public ConsoleService(LogProxy log = null, SerialConsole serial = default)
        {
            _log = log;
            _serial = serial;
            if (serial.IsValid)
                Thread.Start(ReadSerial);
        }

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
            if (text == null)
                return Status.InvalidArgument;
            text = TrustedPrompt.Clean(text);
            s_lock.Enter();
            var held = _prompting;
            var fits = !held || text.Length <= MaxHeldCharacters - _heldCharacters;
            if (held && fits)
            {
                _held.Add(text);
                _heldCharacters += text.Length;
            }

            s_lock.Exit();
            if (!held)
                Output(text);
            return fits ? Status.Ok : Status.QuotaExceeded;
        }

        public Status Prompt(string question, out bool yes)
        {
            var status = Ask(question, canBeOnce: false, out var answer);
            yes = status == Status.Ok && answer == PromptAnswer.Yes;
            return status;
        }

        public Status Ask(string question, out PromptAnswer answer) => Ask(question, canBeOnce: true, out answer);

        private Status Ask(string question, bool canBeOnce, out PromptAnswer answer)
        {
            answer = PromptAnswer.No;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Prompt))
                return Status.MissingRights;
            if (question == null)
                return Status.InvalidArgument;
            s_lock.Enter();
            var busy = _prompting;
            if (!busy)
            {
                _prompting = true;
                _answered = false;
                _pending = '\0';
                _prompt++;
                _question = TrustedPrompt.Clean(question);
                _canBeOnce = canBeOnce;
            }

            s_lock.Exit();
            if (busy)
                return Status.WouldBlock;

            TellPrompting();
            Output(TrustedPrompt.Line(question, canBeOnce));
            var deadline = Clock.MonotonicNanoseconds + PromptTimeoutNanoseconds;
            while (!_answered && Clock.MonotonicNanoseconds < deadline)
                Thread.Sleep(10);
            s_lock.Enter();
            var isAnswered = _answered;
            if (isAnswered)
                answer = _pending == 'y' ? PromptAnswer.Yes : _pending == 'o' ? PromptAnswer.OnlyThisTime : PromptAnswer.No;
            s_lock.Exit();
            var text = answer == PromptAnswer.Yes ? "yes" : answer == PromptAnswer.OnlyThisTime ? "only this time" : "no";
            Output(text + "\n");
            _log?.Audit("trusted prompt: " + TrustedPrompt.Strip(question) + " answered " + text + (isAnswered ? string.Empty : " (timed out)"));
            FinishPrompt();
            return isAnswered ? Status.Ok : Status.TimedOut;
        }

        public Status Type(char character)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Display))
                return Status.MissingRights;
            Typed(character);
            return Status.Ok;
        }

        public Status Answer(ulong prompt, PromptAnswer answer)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Display))
                return Status.MissingRights;
            s_lock.Enter();
            // The first answer counts, from wherever it comes.
            var isTaken = _prompting && !_answered && prompt == _prompt && (answer != PromptAnswer.OnlyThisTime || _canBeOnce);
            if (isTaken)
            {
                _pending = answer == PromptAnswer.Yes ? 'y' : answer == PromptAnswer.OnlyThisTime ? 'o' : 'n';
                _answered = true;
            }

            s_lock.Exit();
            return isTaken ? Status.Ok : Status.NotFound;
        }

        public Status HasScreen(out bool hasScreen)
        {
            hasScreen = false;
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Display))
                return Status.MissingRights;
            s_lock.Enter();
            hasScreen = _screen != null;
            s_lock.Exit();
            return Status.Ok;
        }

        public Status UseScreen(Endpoint screen)
        {
            if (!ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Display))
            {
                screen.Close();
                return Status.MissingRights;
            }

            var proxy = new ConsoleScreenProxy(screen);
            s_output.Enter();
            var status = Status.Ok;
            var recent = _recent.Read();
            for (var i = 0; i < recent.Length && status == Status.Ok; i += PieceCharacters)
                status = proxy.Write(recent.Substring(i, Math.Min(PieceCharacters, recent.Length - i)));

            if (status == Status.Ok)
                status = proxy.SetPrompting(_prompting ? _prompt : 0, _question, _canBeOnce);
            s_lock.Enter();
            var old = _screenEndpoint;
            _screen = status == Status.Ok ? proxy : null;
            _screenEndpoint = status == Status.Ok ? screen : default;
            s_lock.Exit();
            s_output.Exit();
            if (old.IsValid)
                old.Close();
            if (status != Status.Ok)
                screen.Close();
            return status;
        }

        // The screen's keys and order follow the prompt. The state is read with the lock that orders all that is sent there.
        private void TellPrompting()
        {
            s_output.Enter();
            _screen?.SetPrompting(_prompting ? _prompt : 0, _question, _canBeOnce);
            s_output.Exit();
        }

        // What was held back goes out before anything new does.
        private void FinishPrompt()
        {
            while (true)
            {
                s_lock.Enter();
                var held = _held.ToArray();
                _held.Clear();
                _heldCharacters = 0;
                _prompting = held.Length != 0;
                s_lock.Exit();
                if (held.Length == 0)
                    break;
                foreach (var text in held)
                    Output(text);
            }

            TellPrompting();
        }

        // To every attached device, or the debug log while none is.
        private void Output(string text)
        {
            s_lock.Enter();
            var devices = Snapshot();
            s_lock.Exit();
            if (devices == 0)
                Debug.Print(text);
            WriteToDevices(text);
        }

        // Under the lock: a key while the prompt is up: y or n, or o when it can be only this time, then Enter; Backspace clears. Nothing reaches a session. The
        // first Enter settles it: a pasted "n, Enter, y" must not become a yes before Prompt looks.
        private void PromptKey(char character)
        {
            if (_answered)
                return;
            if (character == 'y' || character == 'n' || (character == 'o' && _canBeOnce))
                _pending = character;
            else if (character == '\b')
                _pending = '\0';
            else if (character == '\n' && _pending != '\0')
                _answered = true;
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
            var owner = IpcServer.CallerBadge;
            var left = default(Notification);
            s_lock.Enter();
            var slot = -1;
            for (var i = 0; owner == IConsole.ShellBadge && i < MaxSessions; i++)
            {
                if (_sessions[i] == null || _sessions[i].Owner != owner)
                    continue;
                left = _sessions[i].Ready;      // a shell that crashed left it
                _sessions[i] = null;
            }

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
                _sessions[slot] = new Session(session, owner, ready, _order);
            }

            s_lock.Exit();
            if (left.IsValid)
                left.Close();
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

        public Status EndApp(ulong app)
        {
            if (IpcServer.CallerBadge != IConsole.ApiNativeBadge)
                return Status.MissingRights;
            s_lock.Enter();
            for (var i = 0; i < MaxSessions; i++)
            {
                if (_sessions[i] == null || _sessions[i].Owner != app)
                    continue;
                _sessions[i].Ready.Close();
                _sessions[i] = null;
            }

            s_lock.Exit();
            return Status.Ok;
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
                Debug.Print("subscribed to Input again");
            }
        }

        // What is typed on the kernel's serial port (#149). The owner chose that it may answer the trusted prompt too.
        private void ReadSerial()
        {
            var keys = new SerialKeys();
            var bytes = new byte[SerialReadBytes];
            while (_serial.Read(bytes, out var count) == Status.Ok)
            {
                for (var i = 0; i < count; i++)
                {
                    if (keys.Feed(bytes[i], out var character))
                        Typed(character);
                }
            }
        }

        // As the UART drivers write: a newline as CR LF, and '?' for what is not ASCII.
        private void WriteSerial(string text)
        {
            var bytes = new byte[text.Length * 2];
            var count = 0;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\n')
                    bytes[count++] = (byte)'\r';
                bytes[count++] = c < 0x80 ? (byte)c : (byte)'?';
            }

            _serial.Write(bytes, count);
        }

        private const ulong ResubscribeCheckNanoseconds = 1_000_000_000;

        private void Typed(char character)
        {
            s_lock.Enter();
            if (_prompting)
            {
                PromptKey(character);
                s_lock.Exit();
                return;
            }

            var foreground = Foreground();
            var line = foreground?.Editor.Feed(character);
            if (line != null)
                foreground.Add(line);
            var echo = foreground != null && foreground.Editor.Changed;
            s_lock.Exit();
            // The echo first: what the reader answers comes after the line it answers.
            if (echo)
                WriteToDevices(character == '\b' ? "\b \b" : character.ToString());
            // One whose owner has ended without closing it goes (#216), and the line is for the one before it. Not looked at earlier, as any signal wakes a reader, who would
            // then answer before the echo.
            while (line != null && foreground != null && foreground.Ready.Signal(ReadyBit) != Status.Ok)
            {
                s_lock.Enter();
                Drop(foreground);
                foreground = Foreground();
                foreground?.Add(line);
                s_lock.Exit();
            }
        }

        // Under the lock, unless somebody has closed it by now.
        private void Drop(Session session)
        {
            for (var i = 0; i < MaxSessions; i++)
            {
                if (_sessions[i] != session)
                    continue;
                session.Ready.Close();
                _sessions[i] = null;
            }
        }

        // One text after the other: several threads write.
        private void WriteToDevices(string text)
        {
            s_output.Enter();
            _recent.Add(text);
            Send(text);
            s_output.Exit();
        }

        private void Send(string text)
        {
            if (_screen != null && _screen.Write(text) != Status.Ok)
            {
                s_lock.Enter();
                _screenEndpoint.Close();
                _screenEndpoint = default;
                _screen = null;                 // Display ended: the next one gives its own
                s_lock.Exit();
            }

            if (_serial.IsValid)
                WriteSerial(text);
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

        // Under the lock: how many devices are attached, the kernel's serial port and the screen among them.
        private int Snapshot()
        {
            var count = (_serial.IsValid ? 1 : 0) + (_screen != null ? 1 : 0);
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
