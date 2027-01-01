using System.Threading;

namespace DotOS.User.Runtime
{
    /// <summary>
    /// A mutual-exclusion lock on a futex (#42): 0 free, 1 held, 2 held with waiters (Drepper's "Futexes Are Tricky",
    /// mutex 2). An uncontended enter and exit make no syscall. Not re-entrant. Lives in place (a static field or
    /// non-moving memory), since waiters sleep on its address.
    /// <para>
    /// Whoever runs can take a free lock before one that was just woken, which is fast, and would leave that one out for as long as it goes on (#232). One that
    /// has waited for a while therefore asks for its turn, one thread at a time, and is given the lock without its being free in between.
    /// </para>
    /// </summary>
    public unsafe struct Lock
    {
        private const int Free = 0;
        private const int Held = 1;
        private const int Contended = 2;

        private const int NoTurn = 0;
        private const int Wanted = 1;
        private const int Given = 2;

        private const ulong PatienceNanoseconds = 1_000_000;

        private int _state;
        private int _turn;

        public void Enter()
        {
            // CompareExchange is an acquire on every architecture (on riscv64 through its lr.aqrl).
            if (Interlocked.CompareExchange(ref _state, Held, Free) != Free)
                EnterSlowly();
        }

        public void Exit()
        {
            while (Volatile.Read(ref _turn) != Wanted)
            {
                // Exchange is a full barrier: the critical section's writes are visible before the lock reads free.
                if (Interlocked.Exchange(ref _state, Free) != Contended)
                    return;
                // Who asks looks at the state after that, and this looks at the turn after the state: one of them sees the other.
                if (Volatile.Read(ref _turn) != Wanted)
                {
                    fixed (int* state = &_state)
                        Syscalls.FutexWake((uint*)state, 1, out _);
                    return;
                }

                // Somebody else has it by now: then that one gives it. Otherwise it is held again, and who asked may have been and gone.
                if (Interlocked.CompareExchange(ref _state, Contended, Free) != Free)
                    return;
            }

            // It stays held: only its holder changes.
            fixed (int* turn = &_turn)
            {
                Interlocked.Exchange(ref _turn, Given);
                Syscalls.FutexWake((uint*)turn, 1, out _);
            }
        }

        private void EnterSlowly()
        {
            ulong since = 0;
            fixed (int* state = &_state)
            {
                while (Interlocked.Exchange(ref _state, Contended) != Free)
                {
                    if (since == 0)
                        since = Clock.MonotonicNanoseconds;
                    else if (Clock.MonotonicNanoseconds - since > PatienceNanoseconds && Interlocked.CompareExchange(ref _turn, Wanted, NoTurn) == NoTurn)
                    {
                        WaitForTurn();
                        return;
                    }

                    Syscalls.FutexWait((uint*)state, Contended, 0);
                }
            }
        }

        private void WaitForTurn()
        {
            fixed (int* turn = &_turn)
            {
                // Free only if its holder left before it could see that somebody asks.
                while (Volatile.Read(ref _turn) != Given && Interlocked.Exchange(ref _state, Contended) != Free)
                    Syscalls.FutexWait((uint*)turn, Wanted, 0);
            }

            // Others may sleep at the state, though the one who gave it took it without seeing them.
            Interlocked.Exchange(ref _state, Contended);
            Interlocked.Exchange(ref _turn, NoTurn);
        }
    }
}
