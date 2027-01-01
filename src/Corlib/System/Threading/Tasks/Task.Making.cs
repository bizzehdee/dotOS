using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Internal.Runtime.Threading;

namespace System.Threading.Tasks
{
    public partial class Task
    {
        public static Task<TResult> FromResult<TResult>(TResult result) => new Task<TResult>(result);

        public static Task FromException(Exception exception) => FromException<Nothing>(exception);

        public static Task<TResult> FromException<TResult>(Exception exception)
        {
            if (exception == null)
                throw new ArgumentNullException(nameof(exception));
            var task = new Task<TResult>();
            task.TryFail(exception);
            return task;
        }

        public static Task FromCanceled(CancellationToken cancellationToken) => FromCanceled<Nothing>(cancellationToken);

        public static Task<TResult> FromCanceled<TResult>(CancellationToken cancellationToken)
        {
            if (!cancellationToken.IsCancellationRequested)
                throw new ArgumentOutOfRangeException(nameof(cancellationToken));
            var task = new Task<TResult>();
            task.TryCancel(new TaskCanceledException(null, null, cancellationToken));
            return task;
        }

        public static Task Run(Action action) => Run(action, default);

        /// <param name="cancellationToken">When it is cancelled before the work has begun, the work does not begin.</param>
        public static Task Run(Action action, CancellationToken cancellationToken)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));
            return Started(() =>
            {
                action();
                return default(Nothing);
            }, cancellationToken);
        }

        public static Task<TResult> Run<TResult>(Func<TResult> function) => Run(function, default);

        public static Task<TResult> Run<TResult>(Func<TResult> function, CancellationToken cancellationToken)
        {
            if (function == null)
                throw new ArgumentNullException(nameof(function));
            return Started(function, cancellationToken);
        }

        public static Task Run(Func<Task> function) => Run(function, default);

        /// <summary>The task that it gives is completed when the one that <paramref name="function"/> gives is.</summary>
        public static Task Run(Func<Task> function, CancellationToken cancellationToken)
        {
            if (function == null)
                throw new ArgumentNullException(nameof(function));
            return new Unwrapped<Nothing>(Started(function, cancellationToken), static task => default);
        }

        public static Task<TResult> Run<TResult>(Func<Task<TResult>> function) => Run(function, default);

        public static Task<TResult> Run<TResult>(Func<Task<TResult>> function, CancellationToken cancellationToken)
        {
            if (function == null)
                throw new ArgumentNullException(nameof(function));
            Func<Task> start = () => function();
            return new Unwrapped<TResult>(Started(start, cancellationToken), static task => ((Task<TResult>)task).ResultForAwait);
        }

        private static Task<TResult> Started<TResult>(Func<TResult> function, CancellationToken token)
        {
            if (token.IsCancellationRequested)
                return FromCanceled<TResult>(token);
            var task = new PoolTask<TResult>(function, token);
            Pool.Queue(task.Work);
            return task;
        }

        public static YieldAwaitable Yield() => default;

        public static Task Delay(int millisecondsDelay) => Delay(millisecondsDelay, default);

        /// <param name="millisecondsDelay">-1 for a task that only the token ends.</param>
        public static Task Delay(int millisecondsDelay, CancellationToken cancellationToken)
        {
            if (millisecondsDelay < Timeout.Infinite)
                throw new ArgumentOutOfRangeException(nameof(millisecondsDelay));
            if (cancellationToken.IsCancellationRequested)
                return FromCanceled(cancellationToken);
            return millisecondsDelay == 0 ? CompletedTask : new Delayed(millisecondsDelay, cancellationToken);
        }

        public Task ContinueWith(Action<Task> continuationAction)
        {
            if (continuationAction == null)
                throw new ArgumentNullException(nameof(continuationAction));
            return ContinueWith(task =>
            {
                continuationAction(task);
                return default(Nothing);
            });
        }

        /// <summary>Runs it in the pool after this task, however that ended.</summary>
        public Task<TResult> ContinueWith<TResult>(Func<Task, TResult> continuationFunction)
        {
            if (continuationFunction == null)
                throw new ArgumentNullException(nameof(continuationFunction));
            var task = new PoolTask<TResult>(() => continuationFunction(this), default, Promised);
            AddOrRun(new Following(task.Queue));
            return task;
        }

        /// <summary>This task, or a cancelled one when the token is cancelled first. The work goes on.</summary>
        public Task WaitAsync(CancellationToken cancellationToken)
        {
            if (IsCompleted || !cancellationToken.CanBeCanceled)
                return this;
            return cancellationToken.IsCancellationRequested ? FromCanceled(cancellationToken) : new Waiting<Nothing>(this, cancellationToken);
        }

        /// <summary>Completed when all are: failed with all their exceptions if one of them failed, else cancelled if one of them was.</summary>
        public static Task WhenAll(params Task[] tasks) => new All<Nothing>(Copy(tasks), static all => default);

        public static Task WhenAll(IEnumerable<Task> tasks) => new All<Nothing>(Copy(tasks), static all => default);

        public static Task<TResult[]> WhenAll<TResult>(params Task<TResult>[] tasks) => new All<TResult[]>(CopyAsTasks(tasks), Results<TResult>);

        public static Task<TResult[]> WhenAll<TResult>(IEnumerable<Task<TResult>> tasks) => new All<TResult[]>(CopyAsTasks(Copy(tasks)), Results<TResult>);

        /// <summary>Gives the first one that is completed, however it ended.</summary>
        public static Task<Task> WhenAny(params Task[] tasks) => new Any<Task>(AtLeastOne(Copy(tasks)), static first => first);

        public static Task<Task> WhenAny(IEnumerable<Task> tasks) => new Any<Task>(AtLeastOne(Copy(tasks)), static first => first);

        public static Task<Task<TResult>> WhenAny<TResult>(params Task<TResult>[] tasks) =>
            new Any<Task<TResult>>(AtLeastOne(CopyAsTasks(tasks)), static first => (Task<TResult>)first);

        public static void WaitAll(params Task[] tasks)
        {
            var all = Copy(tasks);
            List<Exception> failures = null;
            foreach (var task in all)
            {
                task.WaitFor(Timeout.Infinite, default);
                if (task.IsCompletedSuccessfully)
                    continue;
                failures ??= new List<Exception>();
                if (task.IsCanceled)
                    failures.Add(new TaskCanceledException(task));
                for (var i = 0; task.IsFaulted && i < task._failures.Length; i++)
                    failures.Add(task._failures[i]);
            }

            if (failures != null)
                throw new AggregateException(failures);
        }

        private static TResult[] Results<TResult>(Task[] tasks)
        {
            var results = new TResult[tasks.Length];
            for (var i = 0; i < results.Length; i++)
                results[i] = ((Task<TResult>)tasks[i]).Result;
            return results;
        }

        private static T[] Copy<T>(IEnumerable<T> tasks)
            where T : Task
        {
            if (tasks == null)
                throw new ArgumentNullException(nameof(tasks));
            var list = new List<T>();
            foreach (var task in tasks)
                list.Add(task);
            return Copy(list.ToArray());
        }

        private static T[] Copy<T>(T[] tasks)
            where T : Task
        {
            if (tasks == null)
                throw new ArgumentNullException(nameof(tasks));
            var copy = new T[tasks.Length];
            for (var i = 0; i < copy.Length; i++)
                copy[i] = tasks[i] ?? throw new ArgumentException("a task is null", nameof(tasks));
            return copy;
        }

        private static Task[] CopyAsTasks<T>(T[] tasks)
            where T : Task
        {
            if (tasks == null)
                throw new ArgumentNullException(nameof(tasks));
            var copy = new Task[tasks.Length];
            for (var i = 0; i < copy.Length; i++)
                copy[i] = tasks[i] ?? throw new ArgumentException("a task is null", nameof(tasks));
            return copy;
        }

        private static Task[] AtLeastOne(Task[] tasks) => tasks.Length != 0 ? tasks : throw new ArgumentException("no tasks", nameof(tasks));

        /// <summary>A function that the pool runs.</summary>
        private sealed class PoolTask<TResult> : Task<TResult>
        {
            private readonly CancellationToken _token;
            private Func<TResult> _function;

            public PoolTask(Func<TResult> function, CancellationToken token, int state = Queued) : base(state)
            {
                _function = function;
                _token = token;
                Work = new PoolWork<TResult>(this);
            }

            public Work Work { get; }

            public void Queue()
            {
                _state = Queued;
                Pool.Queue(Work);
            }

            private protected override void RunIfNotBegun() => Begin();

            public void Begin()
            {
                if (Interlocked.CompareExchange(ref _state, Running, Queued) != Queued)
                    return;
                var function = _function;
                _function = null;
                if (_token.IsCancellationRequested)
                {
                    TryCancel(new TaskCanceledException(null, null, _token));
                    return;
                }

                TResult result;
                try
                {
                    result = function();
                }
                catch (OperationCanceledException cancellation) when (_token.IsCancellationRequested && cancellation.CancellationToken == _token)
                {
                    TryCancel(cancellation);
                    return;
                }
                catch (Exception failure)
                {
                    TryFail(failure);
                    return;
                }

                TrySucceed(result);
            }
        }

        private sealed class PoolWork<TResult> : Work
        {
            private readonly PoolTask<TResult> _task;

            public PoolWork(PoolTask<TResult> task) => _task = task;

            internal override void Execute() => _task.Begin();
        }

        /// <summary>The library's own action, which is short, so that it runs where the task is completed.</summary>
        private class Following : Continuation
        {
            private readonly Action _action;

            public Following(Action action) => _action = action;

            internal override void Run(Task completed, bool mayRunHere) => _action();

            internal override void Execute() => _action();
        }

        /// <summary>The task that a task gives.</summary>
        private sealed class Unwrapped<TResult> : Task<TResult>
        {
            private readonly Func<Task, TResult> _result;

            public Unwrapped(Task<Task> outer, Func<Task, TResult> result)
            {
                _result = result;
                outer.AddOrRun(new Following(() =>
                {
                    if (!outer.IsCompletedSuccessfully)
                        TakeEndOf(outer);
                    else if (outer.Result == null)
                        TryCancel(null);
                    else
                        outer.Result.AddOrRun(new Following(() => End(outer.Result)));
                }));
            }

            private void End(Task inner)
            {
                if (inner.IsCompletedSuccessfully)
                    TrySucceed(_result(inner));
                else
                    TakeEndOf(inner);
            }
        }

        /// <summary>Ends as that one did, which was not well.</summary>
        internal void TakeEndOf(Task other)
        {
            if (other.IsFaulted)
                TryFail(other._failures);
            else
                TryCancel(other._cancellation);
        }

        private sealed class Delayed : Task<Nothing>
        {
            private readonly Alarm _alarm;
            private readonly CancellationTokenRegistration _registration;

            public Delayed(int milliseconds, CancellationToken token)
            {
                if (milliseconds != Timeout.Infinite)
                {
                    _alarm = new Alarm(this);
                    Timers.Add(_alarm, (ulong)milliseconds);
                }

                if (!token.CanBeCanceled)
                    return;
                _registration = token.Register(() =>
                {
                    if (_alarm != null)
                        Timers.Remove(_alarm);
                    TryCancel(new TaskCanceledException(null, null, token));
                });
                // It may have been over before there was a registration to take back.
                if (IsCompleted)
                    _registration.Unregister();
            }

            private void End()
            {
                _registration.Unregister();
                TrySucceed(default);
            }

            private sealed class Alarm : TimedWork
            {
                private readonly Delayed _task;

                public Alarm(Delayed task) => _task = task;

                internal override void Execute() => _task.End();
            }
        }

        private sealed class All<TResult> : Task<TResult>
        {
            private readonly Task[] _tasks;
            private readonly Func<Task[], TResult> _result;
            private int _left;

            public All(Task[] tasks, Func<Task[], TResult> result)
            {
                _tasks = tasks;
                _result = result;
                _left = tasks.Length + 1;
                Action one = EndOne;
                foreach (var task in tasks)
                    task.AddOrRun(new Following(one));
                EndOne();
            }

            private void EndOne()
            {
                if (Interlocked.Add(ref _left, -1) != 0)
                    return;
                List<Exception> failures = null;
                Task canceled = null;
                foreach (var task in _tasks)
                {
                    if (task.IsCanceled)
                        canceled ??= task;
                    for (var i = 0; task.IsFaulted && i < task._failures.Length; i++)
                    {
                        failures ??= new List<Exception>();
                        failures.Add(task._failures[i]);
                    }
                }

                if (failures != null)
                    TryFail(failures.ToArray());
                else if (canceled != null)
                    TryCancel(canceled._cancellation);
                else
                    TrySucceed(_result(_tasks));
            }
        }

        private sealed class Any<TTask> : Task<TTask>
            where TTask : Task
        {
            private readonly Func<Task, TTask> _result;

            public Any(Task[] tasks, Func<Task, TTask> result)
            {
                _result = result;
                foreach (var task in tasks)
                {
                    task.AddOrRun(new First(this));
                    if (IsCompleted)
                        break;
                }
            }

            private sealed class First : Continuation
            {
                private readonly Any<TTask> _any;

                public First(Any<TTask> any) => _any = any;

                internal override bool IsOver => _any.IsCompleted;

                internal override void Run(Task completed, bool mayRunHere) => _any.TrySucceed(_any._result(completed));

                internal override void Execute()
                {
                }
            }
        }

        private protected sealed class Waiting<TResult> : Task<TResult>
        {
            private readonly CancellationTokenRegistration _registration;

            public Waiting(Task task, CancellationToken token)
            {
                _registration = token.Register(() => TryCancel(new TaskCanceledException(null, null, token)));
                task.AddOrRun(new End(this));
            }

            private sealed class End : Continuation
            {
                private readonly Waiting<TResult> _task;

                public End(Waiting<TResult> task) => _task = task;

                internal override bool IsOver => _task.IsCompleted;

                internal override void Run(Task completed, bool mayRunHere)
                {
                    _task._registration.Unregister();
                    if (!completed.IsCompletedSuccessfully)
                        _task.TakeEndOf(completed);
                    else
                        _task.TrySucceed(completed is Task<TResult> withResult ? withResult.Result : default);
                }

                internal override void Execute()
                {
                }
            }
        }
    }
}
