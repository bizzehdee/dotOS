using System.Collections.Generic;
using Internal.Runtime.Threading;

namespace System.Threading.Tasks
{
    public class ParallelOptions
    {
        private int _maxDegreeOfParallelism = -1;

        public CancellationToken CancellationToken { get; set; }

        /// <summary>How many threads at most; -1 for as many as there are CPUs.</summary>
        public int MaxDegreeOfParallelism
        {
            get => _maxDegreeOfParallelism;
            set => _maxDegreeOfParallelism = value is > 0 or -1 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }
    }

    public readonly struct ParallelLoopResult
    {
        internal ParallelLoopResult(bool isCompleted) => IsCompleted = isCompleted;

        public bool IsCompleted { get; }
    }

    /// <summary>
    /// Loops whose rounds run on several threads (#231), in no order. The thread that calls takes part and comes back when all are done. When a round throws, no other begins, and what was
    /// thrown comes in an <see cref="AggregateException"/>.
    /// </summary>
    public static class Parallel
    {
        private static readonly ParallelOptions s_usual = new ParallelOptions();

        public static ParallelLoopResult For(int fromInclusive, int toExclusive, Action<int> body) => For(fromInclusive, toExclusive, s_usual, body);

        public static ParallelLoopResult For(int fromInclusive, int toExclusive, ParallelOptions parallelOptions, Action<int> body)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            return new Loop(fromInclusive, toExclusive, parallelOptions, number => body((int)number)).Run();
        }

        public static ParallelLoopResult For(long fromInclusive, long toExclusive, Action<long> body) => For(fromInclusive, toExclusive, s_usual, body);

        public static ParallelLoopResult For(long fromInclusive, long toExclusive, ParallelOptions parallelOptions, Action<long> body)
        {
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            return new Loop(fromInclusive, toExclusive, parallelOptions, body).Run();
        }

        public static ParallelLoopResult ForEach<TSource>(IEnumerable<TSource> source, Action<TSource> body) => ForEach(source, s_usual, body);

        /// <summary>What is no array or list is gone through first, on this thread.</summary>
        public static ParallelLoopResult ForEach<TSource>(IEnumerable<TSource> source, ParallelOptions parallelOptions, Action<TSource> body)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            if (body == null)
                throw new ArgumentNullException(nameof(body));
            if (source is TSource[] array)
                return new Loop(0, array.Length, parallelOptions, i => body(array[i])).Run();
            if (source is not List<TSource> list)
                list = new List<TSource>(source);
            return new Loop(0, list.Count, parallelOptions, i => body(list[(int)i])).Run();
        }

        public static void Invoke(params Action[] actions) => Invoke(s_usual, actions);

        public static void Invoke(ParallelOptions parallelOptions, params Action[] actions)
        {
            if (actions == null)
                throw new ArgumentNullException(nameof(actions));
            var copy = new Action[actions.Length];
            for (var i = 0; i < copy.Length; i++)
                copy[i] = actions[i] ?? throw new ArgumentException("an action is null", nameof(actions));
            new Loop(0, copy.Length, parallelOptions, i => copy[i]()).Run();
        }

        private sealed class Loop
        {
            private const int PiecesEach = 4;           // a thread takes this part of its share of what is left, so that all end at about the same time

            private readonly Action<long> _body;
            private readonly CancellationToken _token;
            private readonly long _end;
            private readonly int _threads;
            private Gate _gate;
            private long _next;                         // under the gate, as the next two
            private bool _isOver;
            private List<Exception> _failures;
            private int _running;                       // helpers that have begun

            public Loop(long from, long end, ParallelOptions options, Action<long> body)
            {
                if (options == null)
                    throw new ArgumentNullException(nameof(options));
                _body = body;
                _token = options.CancellationToken;
                _next = from;
                _end = end;
                var most = Environment.ProcessorCount;
                if (options.MaxDegreeOfParallelism != -1)
                    most = Math.Min(most, options.MaxDegreeOfParallelism);
                // A difference may be larger than a long.
                var rounds = end > from ? (ulong)end - (ulong)from : 0;
                _threads = rounds < (ulong)most ? Math.Max((int)rounds, 1) : most;
            }

            public ParallelLoopResult Run()
            {
                _token.ThrowIfCancellationRequested();
                var helpers = new Helper[_threads > 1 ? _threads - 1 : 0];
                for (var i = 0; i < helpers.Length; i++)
                {
                    helpers[i] = new Helper(this);
                    Pool.Queue(helpers[i]);
                }

                TakePart();
                // Those that have not begun are not needed any more.
                foreach (var helper in helpers)
                    helper.TryClaim();
                WaitForHelpers();
                if (_failures != null)
                    throw new AggregateException(_failures);
                _token.ThrowIfCancellationRequested();
                return new ParallelLoopResult(true);
            }

            private void TakePart()
            {
                try
                {
                    while (TryTake(out var from, out var end))
                    {
                        for (var i = from; i < end; i++)
                        {
                            if (Volatile.Read(ref _isOver))
                                return;
                            if (_token.IsCancellationRequested)
                            {
                                Volatile.Write(ref _isOver, true);
                                return;
                            }

                            _body(i);
                        }
                    }
                }
                catch (Exception failure)
                {
                    Volatile.Write(ref _isOver, true);
                    var failures = new List<Exception>();
                    _gate.Enter();
                    _failures ??= failures;
                    failures = _failures;
                    _gate.Exit();
                    Add(failures, failure);
                }
            }

            private void Add(List<Exception> failures, Exception failure)
            {
                _gate.Enter();
                try
                {
                    failures.Add(failure);
                }
                finally
                {
                    _gate.Exit();
                }
            }

            private bool TryTake(out long from, out long end)
            {
                _gate.Enter();
                from = _next;
                var left = _end > from ? (ulong)_end - (ulong)from : 0;
                var piece = left / (ulong)(_threads * PiecesEach);
                if (piece == 0 && left != 0)
                    piece = 1;
                end = (long)((ulong)from + piece);
                _next = end;
                _gate.Exit();
                return piece != 0;
            }

            private void WaitForHelpers()
            {
                var running = Volatile.Read(ref _running);
                if (running == 0)
                    return;
                var began = Pool.BeginWait();
                while (running != 0)
                {
                    Host.SleepOn(ref _running, running, 0);
                    running = Volatile.Read(ref _running);
                }

                Pool.EndWait(began);
            }

            private sealed class Helper : Work
            {
                private readonly Loop _loop;
                private int _isClaimed;

                public Helper(Loop loop) => _loop = loop;

                public bool TryClaim() => Interlocked.CompareExchange(ref _isClaimed, 1, 0) == 0;

                internal override void Execute()
                {
                    // Counted first: who claims it after that sees that it runs.
                    Interlocked.Add(ref _loop._running, 1);
                    if (TryClaim())
                        _loop.TakePart();
                    Interlocked.Add(ref _loop._running, -1);
                    Host.Wake(ref _loop._running, 1);
                }
            }
        }
    }
}
