using System.Threading;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// A mutual-exclusion lock on a futex (#42): 0 free, 1 held, 2 held with waiters (Drepper's "Futexes Are Tricky",
    /// mutex 2). An uncontended enter and exit make no syscall. Not re-entrant. Lives in place (a static field or
    /// non-moving memory), since waiters sleep on its address.
    /// </summary>
    internal unsafe struct Lock
    {
        private const int Free = 0;
        private const int Held = 1;
        private const int Contended = 2;

        private int _state;

        public void Enter()
        {
            // CompareExchange is an acquire on every architecture (on riscv64 through its lr.aqrl).
            if (Interlocked.CompareExchange(ref _state, Held, Free) == Free)
                return;
            fixed (int* state = &_state)
            {
                while (Interlocked.Exchange(ref _state, Contended) != Free)
                    Syscalls.FutexWait((uint*)state, Contended, 0);
            }
        }

        public void Exit()
        {
            // Exchange is a full barrier: the critical section's writes are visible before the lock reads free.
            if (Interlocked.Exchange(ref _state, Free) != Contended)
                return;
            fixed (int* state = &_state)
                Syscalls.FutexWake((uint*)state, 1, out _);
        }
    }
}
