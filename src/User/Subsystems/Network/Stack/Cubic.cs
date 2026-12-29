#nullable enable
using System;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// How much may be on its way at once (RFC 5681), with the growth of CUBIC (RFC 9438): after a loss quickly back to where the loss was, slowly
    /// past it, then faster. All in bytes, and times in milliseconds.
    /// </summary>
    internal sealed class Cubic
    {
        private const int InitialSegments = 10;             // RFC 6928
        private const long MostWindow = 4 * 1024 * 1024;
        private const long MostElapsed = 100_000;           // keeps the cube within 64 bits

        private readonly int _segment;
        private long _threshold = long.MaxValue;
        private long _most;                                 // W_max: where the last loss was
        private long _prior;
        private long _friendly;                             // W_est: where Reno would be
        private long _epochWindow;
        private long _climb;                                // K: how long back to W_max
        private ulong _epoch;
        private ulong _lastGrowth;
        private bool _hasEpoch;

        /// <param name="wasLost">The very first segment had to be sent again.</param>
        public Cubic(int segment, bool wasLost)
        {
            _segment = segment;
            Window = (wasLost ? 1 : InitialSegments) * (long)segment;
        }

        public long Window { get; private set; }

        /// <param name="isFull">So much was on its way as was allowed. If not, nothing is known of a larger window.</param>
        public void Acknowledged(long bytes, bool isFull, ulong now, ulong roundTrip)
        {
            if (!isFull)
            {
                // The time without use does not count.
                _epoch += _hasEpoch ? now - _lastGrowth : 0;
                _lastGrowth = now;
                return;
            }

            _lastGrowth = now;
            if (Window < _threshold)
                Window += bytes;                            // all of it, as receivers acknowledge many segments at once (RFC 9293 MUST-58)
            else
                GrowSlowly(bytes, now, roundTrip);
            Window = Math.Min(Window, MostWindow);
        }

        /// <summary>Something was lost while so much was on its way.</summary>
        public void Lost(long inFlight)
        {
            _most = Window < _most ? Window * 17 / 20 : Window;       // fast convergence: room for others
            Reduce(inFlight);
            Window = _threshold;
        }

        /// <summary>Nothing came back at all.</summary>
        /// <param name="isFirst">Not again for the same data.</param>
        public void TimedOut(long inFlight, bool isFirst)
        {
            if (isFirst)
                Reduce(inFlight);
            _most = 0;
            Window = _segment;
        }

        /// <summary>Nothing was sent for a while: what the network can take now is not known.</summary>
        public void Rested()
        {
            Window = Math.Min(Window, InitialSegments * _segment);
            _hasEpoch = false;
        }

        private void Reduce(long inFlight)
        {
            _prior = Window;
            // More can seem to be on its way than the window allowed: what was lost is counted too.
            var reduced = Math.Min(inFlight, Window) * 7 / 10;
            _threshold = Math.Max(reduced, 2 * _segment);
            _hasEpoch = false;
        }

        private void GrowSlowly(long bytes, ulong now, ulong roundTrip)
        {
            if (!_hasEpoch)
            {
                _hasEpoch = true;
                _epoch = now;
                _epochWindow = Window;
                _friendly = Window;
                _most = Math.Max(_most, Window);
                // K^3 = (W_max - cwnd) / C, with C = 0.4 segments per second cubed.
                _climb = CubeRoot((_most - _epochWindow) * 2_500_000 / _segment * 1000);
            }

            var elapsed = (long)Math.Min((now - _epoch + roundTrip) / StackState.Millisecond, MostElapsed) - _climb;
            elapsed = Math.Max(elapsed, -MostElapsed);
            var target = _most + (elapsed * elapsed / 1000 * elapsed / 1000 * _segment / 2500);
            target = Math.Min(target, Window * 3 / 2);
            // 3 * (1 - 0.7) / (1 + 0.7) of a segment in each round trip, or a whole one once it is back.
            _friendly += bytes * _segment / _friendly * (_friendly >= _prior ? 1000 : 529) / 1000;
            if (target > Window)
                Window += (target - Window) * bytes / Window;
            Window = Math.Max(Window, _friendly);
        }

        private static long CubeRoot(long value)
        {
            long low = 0;
            long high = 2_000_000;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (middle * middle * middle <= value)
                    low = middle;
                else
                    high = middle - 1;
            }

            return low;
        }
    }
}
