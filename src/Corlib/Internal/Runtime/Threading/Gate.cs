using System.Threading;

namespace Internal.Runtime.Threading
{
    /// <summary>A lock for the library's own few lines (#231), as the runtime's <c>Lock</c>: 0 free, 1 held, 2 held and waited for. It lives where it was made; objects do not move.</summary>
    internal struct Gate
    {
        private int _state;

        public void Enter()
        {
            if (Interlocked.CompareExchange(ref _state, 1, 0) == 0)
                return;
            while (Interlocked.Exchange(ref _state, 2) != 0)
                Host.SleepOn(ref _state, 2, 0);
        }

        public void Exit()
        {
            if (Interlocked.Exchange(ref _state, 0) == 2)
                Host.Wake(ref _state, 1);
        }
    }
}
