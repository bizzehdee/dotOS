#nullable enable
using System;
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>What the person has to do at the lock.</summary>
    internal enum LockStep
    {
        /// <summary>Nothing: the screen is open.</summary>
        None,

        /// <summary>Wait: it is not known yet whether there is a lock.</summary>
        Starting,
        Unlock,

        /// <summary>Say the PIN that is set, before there can be another.</summary>
        Old,
        New,
        Again,
    }

    /// <summary>
    /// The screen lock (#98, plan §14.1): whether the screen is open, what was typed, and when it is locked. What was typed is compared by <see cref="LockKeeper"/>, since that
    /// takes long: it gets a <see cref="LockWork"/> and says how it went. For one thread at a time, and the same one after the screen was changed for another. Pure: tested on
    /// the host.
    /// </summary>
    internal sealed class ScreenLock
    {
        public const int LeastCharacters = 4;
        public const int MostCharacters = 64;

        /// <summary>So many wrong ones cost nothing. After each further one it waits, twice as long as before.</summary>
        public const int FreeTries = 5;
        public const int TicksPerSecond = 4;
        private const int FirstWaitSeconds = 30;
        private const int MostDoublings = 5;                // 16 minutes

        private readonly char[] _typed = new char[MostCharacters];
        private readonly char[] _first = new char[MostCharacters];     // to compare the second time with
        private int _firstLength;
        private string _hash = string.Empty;
        private int _idleMinutes;
        private int _idle;
        private int _tries;
        private int _wait;
        private LockWork? _work;
        private bool _isToLock;

        public LockStep Step { get; private set; } = LockStep.Starting;

        public bool IsCovering => Step != LockStep.None;

        /// <summary>How many characters were typed, which is all that anybody sees of them.</summary>
        public int Length { get; private set; }

        /// <summary>It is being compared or kept.</summary>
        public bool IsBusy { get; private set; }

        public bool HasLock => _hash.Length != 0;

        /// <summary>Until the next try, rounded up; 0 when it can be now.</summary>
        public int WaitSeconds => (_wait + TicksPerSecond - 1) / TicksPerSecond;

        /// <summary>What went wrong last; empty for nothing.</summary>
        public string Problem { get; private set; } = string.Empty;

        /// <summary>What is kept. It never opens a screen that is locked, but it locks one that was open only because nobody knew of a lock.</summary>
        /// <param name="hash">As <see cref="LockHash"/> writes it; empty for no lock.</param>
        /// <param name="idleMinutes">After how long without input the screen is locked; 0 for never.</param>
        public void Set(string hash, int idleMinutes)
        {
            _idleMinutes = idleMinutes;
            var isNews = hash.Length != 0 && !HasLock;
            if (hash.Length != 0)
                _hash = hash;
            if (isNews)
                Go(LockStep.Unlock);
            else if (Step == LockStep.Starting)
                Go(LockStep.None);
        }

        /// <summary>Locks the screen, or asks for a PIN when there is none yet.</summary>
        public void Lock()
        {
            if (Step == LockStep.None)
                Go(HasLock ? LockStep.Unlock : LockStep.New);
        }

        /// <summary>
        /// The machine is about to sleep (#109): whoever wakes it has to say the PIN, if there is one. That holds also when one is being compared or kept: then the screen is locked
        /// as soon as that is over.
        /// </summary>
        public void Secure()
        {
            _isToLock = IsBusy;
            if (!IsBusy && HasLock)
                Go(LockStep.Unlock);
        }

        /// <summary>Asks for another PIN.</summary>
        public void Change()
        {
            if (Step == LockStep.None)
                Go(HasLock ? LockStep.Old : LockStep.New);
        }

        /// <summary>The person is there.</summary>
        public void Touch() => _idle = 0;

        public void Tick()
        {
            if (_wait > 0)
                _wait--;
            // Also while it asks for a new PIN: whoever comes by could choose one, as the old one was said already.
            if (Step == LockStep.Unlock || !HasLock || _idleMinutes <= 0 || IsBusy || ++_idle < (long)_idleMinutes * 60 * TicksPerSecond)
                return;
            Go(LockStep.Unlock);
        }

        public void Type(char character)
        {
            if (IsBusy || _wait > 0 || Step is LockStep.None or LockStep.Starting || character < ' ' || character == '\u007F' || Length == MostCharacters)
                return;
            _typed[Length++] = character;
            Problem = string.Empty;
        }

        public void Erase()
        {
            if (!IsBusy && Length != 0)
                _typed[--Length] = '\0';
        }

        /// <summary>Leaves everything as it was. A locked screen stays so.</summary>
        public void Cancel()
        {
            if (IsBusy)
                return;
            if (Step is LockStep.Old or LockStep.New or LockStep.Again)
                Go(LockStep.None);
            else
                Forget();
        }

        public void Enter()
        {
            if (IsBusy || _wait > 0)
                return;
            switch (Step)
            {
                case LockStep.Unlock or LockStep.Old when Length != 0:
                    Begin(false);
                    break;
                case LockStep.New when Length == 0 && HasLock:
                    Begin(true);                            // no lock from now on
                    break;
                case LockStep.New when Length < LeastCharacters:
                    Problem = "At least " + LeastCharacters.ToString() + " characters.";
                    break;
                case LockStep.New:
                    Array.Copy(_typed, _first, Length);
                    _firstLength = Length;
                    Forget();
                    Step = LockStep.Again;
                    break;
                case LockStep.Again when IsTheSame():
                    Begin(true);
                    break;
                case LockStep.Again:
                    Go(LockStep.New);
                    Problem = "That was not the same twice.";
                    break;
            }
        }

        /// <summary>What there is to compare or to keep, once.</summary>
        public LockWork? TakeWork()
        {
            var work = _work;
            _work = null;
            return work;
        }

        /// <summary>How the comparison went.</summary>
        public void Compared(bool isRight)
        {
            IsBusy = false;
            if (isRight)
            {
                _tries = 0;
                Go(Step == LockStep.Old ? LockStep.New : LockStep.None);
                return;
            }

            _isToLock = false;
            _tries++;
            if (_tries >= FreeTries)
                _wait = (FirstWaitSeconds << Math.Min(_tries - FreeTries, MostDoublings)) * TicksPerSecond;
            Problem = "That is not right.";
        }

        /// <param name="hash">The one that is kept from now on, empty for no lock; null when it could not be kept.</param>
        public void Kept(string? hash)
        {
            IsBusy = false;
            if (hash == null)
            {
                Go(LockStep.New);
                Problem = "That could not be kept. Nothing has changed.";
                return;
            }

            _hash = hash;
            Go(LockStep.None);
        }

        private void Begin(bool isNew)
        {
            _work = new LockWork(isNew, _typed.AsSpan(0, Length).ToArray(), _hash);
            IsBusy = true;
            Forget();
        }

        private void Go(LockStep step)
        {
            Step = _isToLock && HasLock ? LockStep.Unlock : step;
            _isToLock = false;
            _idle = 0;
            Array.Clear(_first, 0, _first.Length);
            _firstLength = 0;
            Forget();
        }

        private void Forget()
        {
            Array.Clear(_typed, 0, _typed.Length);
            Length = 0;
            Problem = string.Empty;
        }

        private bool IsTheSame()
        {
            var difference = Length ^ _firstLength;
            for (var i = 0; i < MostCharacters; i++)
                difference |= _typed[i] ^ _first[i];
            return difference == 0;
        }
    }

    /// <summary>What <see cref="LockKeeper"/> has to compute.</summary>
    internal sealed class LockWork
    {
        public LockWork(bool isNew, char[] typed, string hash)
        {
            IsNew = isNew;
            Typed = typed;
            Hash = hash;
        }

        /// <summary>It is to be kept, and not to be compared.</summary>
        public bool IsNew { get; }

        /// <summary>To be cleared by whoever took it.</summary>
        public char[] Typed { get; }

        /// <summary>What to compare it with.</summary>
        public string Hash { get; }
    }
}
