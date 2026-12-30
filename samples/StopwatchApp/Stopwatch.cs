using System;

namespace DotOS.Samples.StopwatchApp
{
    /// <summary>Measures time. It asks for the time when it needs it, so nothing has to run meanwhile.</summary>
    public sealed class Stopwatch
    {
        private const ulong NanosecondsPerTenth = 100_000_000;

        private readonly Func<ulong> _now;
        private ulong _before;              // from the times it ran before
        private ulong _started;

        /// <param name="now">Nanoseconds since some moment.</param>
        public Stopwatch(Func<ulong> now) => _now = now;

        public bool IsRunning { get; private set; }

        public ulong Elapsed => _before + (IsRunning ? _now() - _started : 0);

        public void Start()
        {
            if (IsRunning)
                return;
            _started = _now();
            IsRunning = true;
        }

        public void Stop()
        {
            _before = Elapsed;
            IsRunning = false;
        }

        public void Reset()
        {
            _before = 0;
            _started = _now();
        }

        /// <summary>Minutes, seconds and tenths: 1:02.3.</summary>
        public static string Text(ulong nanoseconds)
        {
            var tenths = nanoseconds / NanosecondsPerTenth;
            return $"{tenths / 600}:{tenths / 10 % 60:D2}.{tenths % 10}";
        }
    }
}
