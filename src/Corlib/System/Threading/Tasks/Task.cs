using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Internal.Runtime.Threading;

namespace System.Threading.Tasks
{
    public enum TaskStatus
    {
        Created = 0,
        WaitingForActivation = 1,
        WaitingToRun = 2,
        Running = 3,
        WaitingForChildrenToComplete = 4,
        RanToCompletion = 5,
        Canceled = 6,
        Faulted = 7,
    }

    [Flags]
    public enum TaskCreationOptions
    {
        None = 0,

        /// <summary>What waits for the task runs in the pool, not within the call that completes it. The only option that changes anything here.</summary>
        RunContinuationsAsynchronously = 64,
    }

    /// <summary>
    /// Something that is done at some time (#231): work in the pool, an <c>async</c> method, or a promise that somebody keeps. It ends in one of three ways: done, failed with
    /// exceptions, or cancelled.
    /// </summary>
    public partial class Task : IDisposable
    {
        private protected const int Promised = (int)TaskStatus.WaitingForActivation;
        private protected const int Queued = (int)TaskStatus.WaitingToRun;
        private protected const int Running = (int)TaskStatus.Running;
        private const int Completing = (int)TaskStatus.WaitingForChildrenToComplete;

        private const int DeepestInlining = 16;             // continuations within continuations: a stack has 256 KiB

        private static readonly Continuation s_completed = new ActionContinuation(null, null);

        [ThreadStatic]
        private static int t_depth;

        private protected int _state;
        private int _waiters;
        private Exception[] _failures;
        private Exception _cancellation;
        private Continuation _continuations;                // the newest first; s_completed once they have run
        private readonly bool _runsContinuationsInPool;

        private protected Task(int state, TaskCreationOptions options = TaskCreationOptions.None)
        {
            _state = state;
            if (state > Completing)
                _continuations = s_completed;
            _runsContinuationsInPool = (options & TaskCreationOptions.RunContinuationsAsynchronously) != 0;
        }

        public static Task CompletedTask { get; } = new Task((int)TaskStatus.RanToCompletion);

        public TaskStatus Status
        {
            get
            {
                var state = Volatile.Read(ref _state);
                return state == Completing ? TaskStatus.Running : (TaskStatus)state;
            }
        }

        public bool IsCompleted => Volatile.Read(ref _state) > Completing;

        public bool IsCompletedSuccessfully => Volatile.Read(ref _state) == (int)TaskStatus.RanToCompletion;

        public bool IsCanceled => Volatile.Read(ref _state) == (int)TaskStatus.Canceled;

        public bool IsFaulted => Volatile.Read(ref _state) == (int)TaskStatus.Faulted;

        /// <summary>Why it failed; null when it has not.</summary>
        public AggregateException Exception => IsFaulted ? new AggregateException(_failures) : null;

        internal Exception[] Failures => _failures;

        internal Exception Cancellation => _cancellation;

        /// <summary>It holds nothing that has to be let go.</summary>
        public void Dispose()
        {
        }

        public TaskAwaiter GetAwaiter() => new TaskAwaiter(this);

        public ConfiguredTaskAwaitable ConfigureAwait(bool continueOnCapturedContext) => new ConfiguredTaskAwaitable(this, continueOnCapturedContext);

        public void Wait()
        {
            WaitFor(Timeout.Infinite, default);
            ThrowIfNotDone();
        }

        public bool Wait(int millisecondsTimeout) => Wait(millisecondsTimeout, default);

        public void Wait(CancellationToken cancellationToken) => Wait(Timeout.Infinite, cancellationToken);

        /// <summary>False when the time is over and it is not done.</summary>
        public bool Wait(int millisecondsTimeout, CancellationToken cancellationToken)
        {
            if (millisecondsTimeout < Timeout.Infinite)
                throw new ArgumentOutOfRangeException(nameof(millisecondsTimeout));
            if (!WaitFor(millisecondsTimeout, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }

            ThrowIfNotDone();
            return true;
        }

        private protected void ThrowIfNotDone()
        {
            if (IsFaulted)
                throw new AggregateException(_failures);
            if (IsCanceled)
                throw new AggregateException(new TaskCanceledException(this));
        }

        /// <summary>What <c>await</c> throws: the first failure itself.</summary>
        internal void ThrowForAwait()
        {
            if (IsCompletedSuccessfully)
                return;
            WaitFor(Timeout.Infinite, default);
            if (IsFaulted)
                throw _failures[0];
            if (IsCanceled)
                throw _cancellation ?? new TaskCanceledException(this);
        }

        /// <summary>Until it is completed in any way. False when the time or the token ended the waiting.</summary>
        private protected bool WaitFor(int milliseconds, CancellationToken token)
        {
            if (IsCompleted)
                return true;
            if (milliseconds == Timeout.Infinite && !token.CanBeCanceled)
                RunIfNotBegun();
            var until = milliseconds == Timeout.Infinite ? 0 : Host.Now() + (ulong)milliseconds * 1_000_000;
            // Cancelling wakes those that wait, by the word that completing changes, too.
            var registration = token.Register(WakeWaiters);
            var began = Pool.BeginWait();
            Interlocked.Add(ref _waiters, 1);
            try
            {
                while (true)
                {
                    var state = Volatile.Read(ref _state);
                    if (state > Completing)
                        return true;
                    if (token.IsCancellationRequested)
                        return false;
                    ulong left = 0;
                    if (milliseconds != Timeout.Infinite)
                    {
                        var now = Host.Now();
                        if (now >= until)
                            return false;
                        left = until - now;
                    }

                    // A wake between the look at the token and the sleep would be lost, as the word does not change.
                    if (token.CanBeCanceled)
                        left = left == 0 || left > TokenLook ? TokenLook : left;
                    Host.SleepOn(ref _state, state, left);
                }
            }
            finally
            {
                Interlocked.Add(ref _waiters, -1);
                Pool.EndWait(began);
                registration.Dispose();
            }
        }

        private const ulong TokenLook = 10_000_000;

        private void WakeWaiters() => Host.Wake(ref _state, int.MaxValue);

        // The thread that waits can do it as well.
        private protected virtual void RunIfNotBegun()
        {
        }

        /// <summary>Takes the right to complete it. Nobody else has it then, and <see cref="Finish"/> has to follow.</summary>
        private protected bool TryBeginCompleting()
        {
            while (true)
            {
                var state = Volatile.Read(ref _state);
                if (state >= Completing)
                    return false;
                if (Interlocked.CompareExchange(ref _state, Completing, state) == state)
                    return true;
            }
        }

        private protected void Finish(TaskStatus how)
        {
            Interlocked.Exchange(ref _state, (int)how);
            // The exchange is a full barrier: who came to wait before it is counted, and who comes after it sees the new state.
            if (Volatile.Read(ref _waiters) != 0)
                WakeWaiters();
            var continuation = Reversed(Interlocked.Exchange(ref _continuations, s_completed));
            while (continuation != null)
            {
                var next = continuation.Next;
                continuation.Next = null;
                continuation.Run(this, !_runsContinuationsInPool);
                continuation = next;
            }
        }

        internal bool TryFail(Exception failure) => TryFail(new[] { failure });

        internal bool TryFail(Exception[] failures)
        {
            if (!TryBeginCompleting())
                return false;
            _failures = failures;
            Finish(TaskStatus.Faulted);
            return true;
        }

        /// <param name="cancellation">What <c>await</c> is to throw; null for one that is made then.</param>
        internal bool TryCancel(Exception cancellation)
        {
            if (!TryBeginCompleting())
                return false;
            _cancellation = cancellation;
            Finish(TaskStatus.Canceled);
            return true;
        }

        // In the order in which they came.
        private static Continuation Reversed(Continuation newest)
        {
            Continuation result = null;
            while (newest != null)
            {
                var next = newest.Next;
                newest.Next = result;
                result = newest;
                newest = next;
            }

            return result;
        }

        /// <summary>False when it is completed already: then nobody runs it.</summary>
        internal bool TryAdd(Continuation continuation)
        {
            while (true)
            {
                var first = Volatile.Read(ref _continuations);
                if (first == s_completed)
                    return false;
                // One that nobody waits for any more goes: WhenAny in a loop, with a task that stays, would leave one each time.
                continuation.Next = first is { IsOver: true } ? first.Next : first;
                if (Interlocked.CompareExchange(ref _continuations, continuation, first) == first)
                    return true;
            }
        }

        /// <summary>Runs it when this is completed, at once if it is.</summary>
        internal void AddOrRun(Continuation continuation)
        {
            if (!TryAdd(continuation))
                continuation.Run(this, true);
        }

        /// <summary>For <c>await</c>: goes on with <paramref name="action"/> afterwards, in the caller's context if it has one and <paramref name="inContext"/>.</summary>
        internal void GoOnWith(Action action, bool inContext)
        {
            var continuation = new ActionContinuation(action, inContext ? SynchronizationContext.Current : null);
            if (!TryAdd(continuation))
                continuation.Run(this, false);
        }

        /// <summary>What is to happen when a task is completed.</summary>
        internal abstract class Continuation : Work
        {
            internal Continuation Next;

            /// <summary>It has nothing to do any more.</summary>
            internal virtual bool IsOver => false;

            /// <param name="mayRunHere">Otherwise it has to go to the pool, if it runs a program's code.</param>
            internal abstract void Run(Task completed, bool mayRunHere);
        }

        /// <summary>The rest of an <c>async</c> method, or another action.</summary>
        internal sealed class ActionContinuation : Continuation
        {
            private static readonly SendOrPostCallback s_call = action => ((Action)action)();

            private readonly Action _action;
            private readonly SynchronizationContext _context;

            public ActionContinuation(Action action, SynchronizationContext context)
            {
                _action = action;
                _context = context;
            }

            internal override void Run(Task completed, bool mayRunHere)
            {
                var current = SynchronizationContext.Current;
                if (_context != null && _context != current)
                    _context.Post(s_call, _action);
                // What did not ask for a context must not hold up a thread that has one.
                else if (!mayRunHere || _context != current || t_depth >= DeepestInlining)
                    Hand();
                else
                    Execute();
            }

            internal void Hand()
            {
                if (_context != null)
                    _context.Post(s_call, _action);
                else
                    Pool.Queue(this);
            }

            internal override void Execute()
            {
                t_depth++;
                try
                {
                    _action();
                }
                finally
                {
                    t_depth--;
                }
            }
        }
    }

    /// <summary>A <see cref="Task"/> with a result.</summary>
    public class Task<TResult> : Task
    {
        private TResult _result;

        internal Task(int state, TaskCreationOptions options = TaskCreationOptions.None) : base(state, options)
        {
        }

        internal Task(TResult result) : base((int)TaskStatus.RanToCompletion) => _result = result;

        internal Task() : base(Promised)
        {
        }

        /// <summary>Waits for it.</summary>
        public TResult Result
        {
            get
            {
                if (!IsCompletedSuccessfully)
                    Wait();
                return _result;
            }
        }

        internal TResult ResultForAwait
        {
            get
            {
                ThrowForAwait();
                return _result;
            }
        }

        public new TaskAwaiter<TResult> GetAwaiter() => new TaskAwaiter<TResult>(this);

        public new ConfiguredTaskAwaitable<TResult> ConfigureAwait(bool continueOnCapturedContext) => new ConfiguredTaskAwaitable<TResult>(this, continueOnCapturedContext);

        internal bool TrySucceed(TResult result)
        {
            if (!TryBeginCompleting())
                return false;
            _result = result;
            Finish(TaskStatus.RanToCompletion);
            return true;
        }

        public Task ContinueWith(Action<Task<TResult>> continuationAction)
        {
            if (continuationAction == null)
                throw new ArgumentNullException(nameof(continuationAction));
            return base.ContinueWith(task => continuationAction((Task<TResult>)task));
        }

        public Task<TNewResult> ContinueWith<TNewResult>(Func<Task<TResult>, TNewResult> continuationFunction)
        {
            if (continuationFunction == null)
                throw new ArgumentNullException(nameof(continuationFunction));
            return base.ContinueWith(task => continuationFunction((Task<TResult>)task));
        }

        /// <summary>This task's result, or a cancelled task when the token is cancelled first. The work goes on.</summary>
        public new Task<TResult> WaitAsync(CancellationToken cancellationToken)
        {
            if (IsCompleted || !cancellationToken.CanBeCanceled)
                return this;
            return cancellationToken.IsCancellationRequested ? FromCanceled<TResult>(cancellationToken) : new Waiting<TResult>(this, cancellationToken);
        }
    }

    /// <summary>The result of a task that has none.</summary>
    internal struct Nothing
    {
    }
}
