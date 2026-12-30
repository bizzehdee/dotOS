#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.TerminalSubsystem
{
    /// <summary>
    /// The terminal of one window (#99), as its shell and the apps started there see it: <see cref="IConsole"/> without devices and without the trusted prompt, which stays with
    /// Display. What is typed goes to who reads it here, and into no log. Its own thread serves it; the window's shows <see cref="Text"/> between <see cref="Enter"/> and
    /// <see cref="Leave"/>.
    /// </summary>
    internal sealed class TerminalConsole : IConsole
    {
        private readonly LineSessions _sessions = new LineSessions();
        private readonly Action _changed;
        private Lock _lock = new Lock();
        private bool _isTold;                       // under the lock

        /// <param name="changed">Called when there is something new to show, from any thread, and not again until <see cref="Enter"/> was called.</param>
        public TerminalConsole(Action changed) => _changed = changed;

        /// <summary>Only between <see cref="Enter"/> and <see cref="Leave"/>.</summary>
        public TerminalText Text { get; } = new TerminalText();

        public void Enter()
        {
            _lock.Enter();
            _isTold = false;
        }

        public void Leave() => _lock.Exit();

        /// <summary>What the person typed. Shown first, so that an answer comes after what it answers.</summary>
        public void Type(char character)
        {
            _lock.Enter();
            var reader = _sessions.Type(character, out var isEchoed, out var line);
            if (isEchoed)
                Text.Write(character == '\b' ? "\b \b" : new string(character, 1));
            while (reader != null && reader.Ready.Signal(LineSessions.ReadyBit) != Status.Ok)
                reader = _sessions.PassOn(reader, line!);
            Tell(isEchoed);
        }

        public Status Write(string text)
        {
            if (text == null)
                return Status.InvalidArgument;
            _lock.Enter();
            Text.Write(text);
            Tell(text.Length != 0);
            return Status.Ok;
        }

        public Status Open(Notification ready, out ulong session)
        {
            var owner = IpcServer.CallerBadge;
            _lock.Enter();
            var status = _sessions.Open(owner, ready, replaces: owner == IConsole.ShellBadge, out session);
            _lock.Exit();
            return status;
        }

        public Status Read(ulong session, out string line)
        {
            _lock.Enter();
            var status = _sessions.Read(IpcServer.CallerBadge, session, out line);
            _lock.Exit();
            return status;
        }

        public Status Close(ulong session)
        {
            _lock.Enter();
            var status = _sessions.Close(IpcServer.CallerBadge, session);
            _lock.Exit();
            return status;
        }

        public Status EndApp(ulong app)
        {
            if (IpcServer.CallerBadge != IConsole.ApiNativeBadge)
                return Status.MissingRights;
            _lock.Enter();
            _sessions.End(app);
            _lock.Exit();
            return Status.Ok;
        }

        // The rest is Console's alone.
        public Status AttachDevice(Endpoint device)
        {
            device.Close();
            return Status.MissingRights;
        }

        public Status Prompt(string question, out bool yes)
        {
            yes = false;
            return Status.MissingRights;
        }

        public Status Ask(string question, out PromptAnswer answer)
        {
            answer = PromptAnswer.No;
            return Status.MissingRights;
        }

        Status IConsole.Type(char character) => Status.MissingRights;

        public Status HasScreen(out bool hasScreen)
        {
            hasScreen = false;
            return Status.MissingRights;
        }

        public Status UseScreen(Endpoint screen)
        {
            screen.Close();
            return Status.MissingRights;
        }

        public Status Answer(ulong prompt, PromptAnswer answer) => Status.MissingRights;

        // Leaves the lock. A program that writes much makes the window paint often, but not once for each line.
        private void Tell(bool isNew)
        {
            var isFirst = isNew && !_isTold;
            _isTold |= isNew;
            _lock.Exit();
            if (isFirst)
                _changed();
        }
    }
}
