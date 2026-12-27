using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Subsystems
{
    /// <summary>
    /// One question to the owner at the trusted prompt (#61, #78), for a part of developer mode: asked once, when something first needs it. The
    /// answer stands until the machine restarts, and anything but a clear yes is a no.
    /// </summary>
    internal sealed class OwnerConsent
    {
        private readonly string _question;
        private readonly Action<bool> _answered;
        private Lock _lock = new Lock();
        private ConsoleProxy _prompt;
        private State _state;

        /// <param name="answered">Called with the answer, on a thread of its own.</param>
        public OwnerConsent(string question, Action<bool> answered)
        {
            _question = question;
            _answered = answered;
        }

        private enum State
        {
            NotAsked,
            Asking,
            Given,
            Refused,
        }

        public bool IsGiven
        {
            get
            {
                _lock.Enter();
                var isGiven = _state == State.Given;
                _lock.Exit();
                return isGiven;
            }
        }

        /// <summary>Console with the prompt role, once; takes <paramref name="console"/> over.</summary>
        public Status UsePrompt(Endpoint console)
        {
            _lock.Enter();
            var isFirst = _prompt == null;
            if (isFirst)
                _prompt = new ConsoleProxy(console);
            _lock.Exit();
            if (!isFirst)
                console.Close();
            return isFirst ? Status.Ok : Status.MissingRights;
        }

        /// <summary>
        /// Ok when the owner said yes, <see cref="Status.WouldBlock"/> while they are asked, <see cref="Status.MissingRights"/> after a no or when
        /// there is no prompt.
        /// </summary>
        public Status Request()
        {
            _lock.Enter();
            var ask = _state == State.NotAsked && _prompt != null;
            if (ask)
                _state = State.Asking;
            var state = _state;
            _lock.Exit();
            if (!ask)
                return state == State.Given ? Status.Ok : state == State.Asking ? Status.WouldBlock : Status.MissingRights;

            // On a thread of its own: the owner may take two minutes, and Console may need the caller to be restarted meanwhile.
            if (Thread.Start(Ask) != null)
                return Status.WouldBlock;
            _lock.Enter();
            _state = State.NotAsked;
            _lock.Exit();
            return Status.QuotaExceeded;
        }

        private void Ask()
        {
            var status = _prompt.Prompt(_question, out var yes);
            var isGiven = status == Status.Ok && yes;
            _lock.Enter();
            _state = isGiven ? State.Given : State.Refused;
            _lock.Exit();
            _answered(isGiven);
        }
    }
}
