namespace DotKernel.Processes
{
    /// <summary>
    /// When a supervisor restarts what it watches (#58; Device's policy since #51): after 100 ms, doubling with each crash
    /// still within a minute, at most 5 s; after more than 5 crashes in a minute it gives up. Init, Device and ApiNative
    /// share it. Not thread-safe: one per supervised thing, used by its watcher. Pure: tested on the host.
    /// </summary>
    public sealed class RestartPolicy
    {
        public const ulong WindowNanoseconds = 60_000_000_000;
        public const int MaxCrashes = 5;
        private const ulong FirstDelayMilliseconds = 100;
        private const ulong MaxDelayMilliseconds = 5000;
        private const int History = MaxCrashes + 3;

        private readonly ulong[] _crashes = new ulong[History];
        private int _count;

        /// <summary>
        /// Records a crash at monotonic <paramref name="now"/>: false to give up, otherwise how long to wait before restarting.
        /// <paramref name="recent"/> counts the crashes within the window, this one included.
        /// </summary>
        public bool ShouldRestart(ulong now, out ulong delayMilliseconds, out int recent)
        {
            _crashes[_count % History] = now;
            _count++;
            recent = 0;
            var stored = _count < History ? _count : History;
            for (var i = 0; i < stored; i++)
            {
                if (now - _crashes[i] <= WindowNanoseconds)
                    recent++;
            }

            delayMilliseconds = 0;
            if (recent > MaxCrashes)
                return false;
            var delay = FirstDelayMilliseconds << (recent - 1);
            delayMilliseconds = delay < MaxDelayMilliseconds ? delay : MaxDelayMilliseconds;
            return true;
        }
    }
}
