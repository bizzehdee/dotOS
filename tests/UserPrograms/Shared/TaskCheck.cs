#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DotOS.Tests
{
    /// <summary>
    /// Tasks in every arrangement (#231), each writing down what happens in which order. The host tests run it on .NET and the kernel tests on each architecture, and both have to write
    /// the same. Where .NET leaves an order open, a case does not write it.
    /// </summary>
    public static partial class TaskCheck
    {
        private sealed class Own : Exception
        {
            public Own(string message) : base(message)
            {
            }
        }

        public static string Run()
        {
            var log = new StringBuilder();
            Case(log, "completed at once", CompletedAtOnce);
            Case(log, "order of an async method", Order);
            Case(log, "results", Results);
            Case(log, "await in a loop", Loop);
            Case(log, "await in try, catch and finally", InHandlers);
            Case(log, "failure", Failure);
            Case(log, "failure before the first await", FailureAtOnce);
            Case(log, "wait for a failure", WaitForFailure);
            Case(log, "cancelled by its token", CancelledByToken);
            Case(log, "cancelled without a token", CancelledWithoutToken);
            Case(log, "cancelled before it began", CancelledBefore);
            Case(log, "WhenAll", WhenAll);
            Case(log, "WhenAll with failures", WhenAllFailures);
            Case(log, "WhenAll with mixtures", WhenAllMixtures);
            Case(log, "WhenAny", WhenAny);
            Case(log, "completion sources", Sources);
            Case(log, "several continuations", Continuations);
            Case(log, "ContinueWith", ContinueWith);
            Case(log, "deep recursion", DeepRecursion);
            Case(log, "long chain", LongChain);
            Case(log, "Delay", Delay);
            Case(log, "Delay cancelled", DelayCancelled);
            Case(log, "waiting with a limit", WaitWithLimit);
            Case(log, "WaitAsync", WaitAsync);
            Case(log, "WaitAll", WaitAll);
            Case(log, "token callbacks", TokenCallbacks);
            Case(log, "linked tokens", LinkedTokens);
            Case(log, "CancelAfter", CancelAfter);
            Case(log, "context", Context);
            Case(log, "async void", AsyncVoid);
            Case(log, "tuples", Tuples);
            Case(log, "generics", Generics);
            Case(log, "waiting inside the pool", WaitingInside);
            Case(log, "Parallel.For", ParallelFor);
            Case(log, "Parallel.For in itself", ParallelNested);
            Case(log, "Parallel failures", ParallelFailures);
            Case(log, "Parallel cancelled", ParallelCancelled);
            Case(log, "Parallel.ForEach and Invoke", ParallelOthers);
            Case(log, "wrong arguments", WrongArguments);
            return log.ToString();
        }

        /// <summary>The one that runs, for who watches whether it ends.</summary>
        public static string Current { get; private set; } = "";

        private static void Case(StringBuilder log, string name, Func<StringBuilder, Task> what)
        {
            Current = name;
            log.Append(name).Append(": ");
            try
            {
                what(log).GetAwaiter().GetResult();
                log.Append("end");
            }
            catch (Exception exception)
            {
                log.Append("out of it: ").Append(Describe(exception));
            }

            log.Append('\n');
        }

        private static string Describe(Exception? exception)
        {
            switch (exception)
            {
                case null: return "none";
                case Own: return exception.Message;
                case TaskCanceledException: return "task cancelled";
                case OperationCanceledException: return "cancelled";
                case AggregateException aggregate:
                    var text = "all of";
                    foreach (var inner in aggregate.InnerExceptions)
                        text += " " + Describe(inner);
                    return text;
                case ArgumentOutOfRangeException: return "out of range";
                case ArgumentNullException: return "null";
                case ArgumentException: return "argument";
                case InvalidOperationException: return "invalid";
                default: return "another";
            }
        }

        private static string Of(Task task) =>
            (task.IsCompletedSuccessfully ? "done" : task.IsFaulted ? "failed" : task.IsCanceled ? "cancelled" : "open") + "/" + ((int)task.Status).ToString() + "/" + Describe(task.Exception);

        private static async Task<T> Later<T>(T value)
        {
            await Task.Yield();
            return value;
        }

        private static async Task FailLater(string what)
        {
            await Task.Yield();
            throw new Own(what);
        }

        // Waits for it without throwing what it ended with.
        private static async Task Ended(Task task) => await Task.WhenAny(task);

        private static async Task CompletedAtOnce(StringBuilder log)
        {
            await Task.CompletedTask;
            log.Append(await Task.FromResult(5)).Append("; ").Append(Of(Task.CompletedTask)).Append("; ");
            log.Append(Of(NoAwait(false))).Append("; ").Append(Of(NoAwait(true))).Append("; ");
        }

#pragma warning disable CS1998 // no await: that is the case
        private static async Task NoAwait(bool fails)
        {
            if (fails)
                throw new Own("at once");
        }
#pragma warning restore CS1998

        private static async Task Order(StringBuilder log)
        {
            var gate = new TaskCompletionSource();
            var inner = Inner(log, gate.Task);
            log.Append("back in the caller; ").Append(Of(inner)).Append("; ");
            gate.SetResult();
            await inner;
            log.Append("after; ");
        }

        private static async Task Inner(StringBuilder log, Task gate)
        {
            log.Append("begins; ");
            await gate;
            log.Append("goes on; ");
        }

        private static async Task Results(StringBuilder log)
        {
            log.Append(await Task.Run(() => 7)).Append("; ").Append(await Task.Run(() => "text")).Append("; ");
            log.Append(await Task.Run(async () =>
            {
                await Task.Yield();
                return 2.5;
            }) * 2).Append("; ").Append(Later(9).Result).Append("; ");
            await Task.Run(() => log.Append("action; "));
            await Task.Run(async () =>
            {
                await Task.Delay(1);
                log.Append("async action; ");
            });
        }

        private static async Task Loop(StringBuilder log)
        {
            long a = 1, b = 2;
            var text = "";
            for (var i = 0; i < 50; i++)
            {
                a += await Later(i) * b;
                b ^= a + (i % 3 == 0 ? await Task.FromResult(i) : await Task.Run(() => i * 2));
                if (i % 10 == 0)
                    text += i.ToString() + ",";
            }

            log.Append(a).Append(' ').Append(b).Append(' ').Append(text).Append("; ");
        }

        private static async Task InHandlers(StringBuilder log)
        {
            try
            {
                try
                {
                    log.Append(await Later("try")).Append("; ");
                    await FailLater("x");
                }
                catch (Own exception) when (exception.Message == "x")
                {
                    log.Append(await Later("catch")).Append("; ");
                    throw;
                }
                finally
                {
                    log.Append(await Later("finally")).Append("; ");
                }
            }
            catch (Own exception)
            {
                log.Append("again ").Append(exception.Message).Append("; ");
            }
        }

        private static async Task Failure(StringBuilder log)
        {
            var task = FailLater("later");
            await Ended(task);
            log.Append(Of(task)).Append("; ");
            for (var i = 0; i < 2; i++)
            {
                try
                {
                    await task;
                }
                catch (Own exception)
                {
                    log.Append(exception.Message).Append("; ");
                }
            }

            await Task.Run(() => throw new Own("in the pool"));
        }

        private static async Task FailureAtOnce(StringBuilder log)
        {
            var task = NoAwait(true);
            log.Append("nothing thrown yet; ");
            await task;
        }

        private static Task WaitForFailure(StringBuilder log)
        {
            foreach (var what in new Action[] { () => FailLater("wait").Wait(), () => Task.Run(new Func<int>(() => throw new Own("result"))).Result.ToString(), () => FailLater("awaiter").GetAwaiter().GetResult() })
            {
                try
                {
                    what();
                }
                catch (Exception exception)
                {
                    log.Append(Describe(exception)).Append("; ");
                }
            }

            return Task.CompletedTask;
        }

        private static async Task CancelledByToken(StringBuilder log)
        {
            using var source = new CancellationTokenSource();
            var begun = new TaskCompletionSource();
            var task = Task.Run(() =>
            {
                begun.SetResult();
                while (true)
                    source.Token.ThrowIfCancellationRequested();
            }, source.Token);
            await begun.Task;
            source.Cancel();
            await Ended(task);
            log.Append(Of(task)).Append("; ").Append(source.IsCancellationRequested).Append("; ");
            try
            {
                task.Wait();
            }
            catch (Exception exception)
            {
                log.Append(Describe(exception)).Append("; ");
            }

            await task;
        }

        private static async Task CancelledWithoutToken(StringBuilder log)
        {
            var inPool = Task.Run(new Action(() => throw new OperationCanceledException()));
            await Ended(inPool);
            log.Append(Of(inPool)).Append("; ");
            var inMethod = Cancels();
            await Ended(inMethod);
            log.Append(Of(inMethod)).Append("; ");
            var inBoth = Task.Run(Cancels);
            await Ended(inBoth);
            log.Append(Of(inBoth)).Append("; ");
            await inMethod;
        }

        private static async Task Cancels()
        {
            await Task.Yield();
            throw new OperationCanceledException();
        }

        private static async Task CancelledBefore(StringBuilder log)
        {
            var token = new CancellationToken(true);
            var task = Task.Run(() => log.Append("must not run; "), token);
            await Ended(task);
            log.Append(Of(task)).Append("; ").Append(Of(Task.FromCanceled(token))).Append("; ").Append(Of(Task.Delay(1000, token))).Append("; ");
            await task;
        }

        private static async Task WhenAll(StringBuilder log)
        {
            foreach (var number in await Task.WhenAll(Later(1), Task.FromResult(2), Task.Run(() => 3)))
                log.Append(number).Append(' ');
            await Task.WhenAll(Task.Delay(2), Task.CompletedTask, Later("x"));
            log.Append((await Task.WhenAll(new List<Task<string>> { Later("a"), Later("b") }))[1]).Append(' ');
            log.Append(Of(Task.WhenAll())).Append("; ");
        }

        private static async Task WhenAllFailures(StringBuilder log)
        {
            // One after the other: .NET has them in the order in which they failed.
            var one = FailLater("one");
            await Ended(one);
            var all = Task.WhenAll(one, Later(2), FailLater("two"));
            await Ended(all);
            log.Append(Of(all)).Append("; ");
            await all;
        }

        private static async Task WhenAllMixtures(StringBuilder log)
        {
            var canceled = Task.FromCanceled(new CancellationToken(true));
            Func<Task>[] kinds = { () => Later(1), () => FailLater("f"), () => canceled };
            for (var i = 0; i < 27; i++)
            {
                var all = Task.WhenAll(kinds[i % 3](), kinds[i / 3 % 3](), kinds[i / 9]());
                await Ended(all);
                log.Append(Of(all)).Append(' ');
            }
        }

        private static async Task WhenAny(StringBuilder log)
        {
            var never = new TaskCompletionSource<int>();
            var first = await Task.WhenAny(never.Task, Later(4));
            log.Append(await first).Append("; ");
            log.Append(Of(await Task.WhenAny(never.Task, FailLater("any")))).Append("; ");
            for (var i = 0; i < 1000; i++)
                await Task.WhenAny(never.Task, Task.FromResult(i));
            log.Append(Of(never.Task)).Append("; ");
            never.SetResult(6);
            log.Append(await never.Task).Append("; ");
        }

        private static async Task Sources(StringBuilder log)
        {
            var source = new TaskCompletionSource<string>();
            log.Append(Of(source.Task)).Append("; ").Append(source.TrySetResult("first")).Append(' ').Append(source.TrySetResult("second")).Append(' ').Append(source.TrySetException(new Own("x")))
                .Append(' ').Append(await source.Task).Append("; ");
            try
            {
                source.SetResult("third");
            }
            catch (InvalidOperationException)
            {
                log.Append("twice is invalid; ");
            }

            var canceled = new TaskCompletionSource();
            canceled.SetCanceled();
            log.Append(Of(canceled.Task)).Append("; ");
            var failed = new TaskCompletionSource();
            failed.SetException(new Own("set"));
            await failed.Task;
        }

        private static async Task Continuations(StringBuilder log)
        {
            var gate = new TaskCompletionSource();
            var waiting = new Task<int>[4];
            for (var i = 0; i < waiting.Length; i++)
                waiting[i] = After(gate.Task, i);
            log.Append(Of(waiting[0])).Append("; ");
            gate.SetResult();
            foreach (var number in await Task.WhenAll(waiting))
                log.Append(number).Append(' ');
        }

        private static async Task<int> After(Task gate, int number)
        {
            await gate.ConfigureAwait(false);
            return number * 10;
        }

        private static async Task ContinueWith(StringBuilder log)
        {
            log.Append(await Later(3).ContinueWith(task => task.Result + 1)).Append("; ");
            await FailLater("seen").ContinueWith(task => log.Append(Of(task)).Append("; "));
            await Task.CompletedTask.ContinueWith(task => throw new Own("in the continuation"));
        }

        private static async Task DeepRecursion(StringBuilder log) => log.Append(await Down(2000)).Append("; ").Append(await DownLater(200)).Append("; ");

        private static async Task<int> Down(int depth)
        {
            if (depth % 100 == 0)
                await Task.Yield();
            return depth == 0 ? 0 : await Down(depth - 1) + 1;
        }

        private static async Task<int> DownLater(int depth) => depth == 0 ? await Later(0) : await DownLater(depth - 1).ConfigureAwait(false) + 1;

        // Each waits for the one before: completing the first completes all.
        private static async Task LongChain(StringBuilder log)
        {
            var first = new TaskCompletionSource<int>();
            var last = first.Task;
            for (var i = 0; i < 20000; i++)
                last = Next(last);
            first.SetResult(1);
            log.Append(await last).Append("; ");
        }

        private static async Task<int> Next(Task<int> before) => await before + 1;

        private static async Task Delay(StringBuilder log)
        {
            var order = new List<int>();
            async Task After(int milliseconds)
            {
                await Task.Delay(milliseconds);
                lock_.Wait();
                order.Add(milliseconds);
                lock_.Set();
            }

            await Task.WhenAll(After(300), After(100), After(200), After(0));
            foreach (var each in order)
                log.Append(each).Append(' ');
        }

        // One at a time, without the library's lock, which dotOS does not have.
        private static readonly Turn lock_ = new Turn();

        private sealed class Turn
        {
            private int _isTaken;

            public void Wait()
            {
                while (Interlocked.CompareExchange(ref _isTaken, 1, 0) != 0)
                {
                }
            }

            public void Set() => Volatile.Write(ref _isTaken, 0);
        }

        private static async Task DelayCancelled(StringBuilder log)
        {
            using var source = new CancellationTokenSource();
            var delay = Task.Delay(100_000, source.Token);
            var forEver = Task.Delay(Timeout.Infinite, source.Token);
            log.Append(Of(delay)).Append("; ");
            source.Cancel();
            await Ended(delay);
            await Ended(forEver);
            log.Append(Of(delay)).Append(' ').Append(Of(forEver)).Append("; ");
            await delay;
        }

        private static async Task WaitWithLimit(StringBuilder log)
        {
            var never = new TaskCompletionSource();
            log.Append(never.Task.Wait(5)).Append(' ').Append(never.Task.Wait(0)).Append(' ').Append(Later(1).Wait(60_000)).Append("; ");
            using var source = new CancellationTokenSource(20);
            try
            {
                never.Task.Wait(source.Token);
            }
            catch (OperationCanceledException exception)
            {
                log.Append("its token: ").Append(exception.CancellationToken == source.Token).Append("; ");
            }

            await Task.CompletedTask;
        }

        private static async Task WaitAsync(StringBuilder log)
        {
            using var source = new CancellationTokenSource();
            var slow = new TaskCompletionSource<int>();
            var waiting = slow.Task.WaitAsync(source.Token);
            log.Append(await Later(8).WaitAsync(source.Token)).Append("; ");
            source.Cancel();
            await Ended(waiting);
            log.Append(Of(waiting)).Append(' ').Append(Of(slow.Task)).Append("; ");
            await ((Task)waiting).WaitAsync(source.Token);
        }

        private static Task WaitAll(StringBuilder log)
        {
            Task.WaitAll(Later(1), Task.Delay(1));
            Task.WaitAll(FailLater("a"), Later(1), FailLater("b"));
            return Task.CompletedTask;
        }

        private static async Task TokenCallbacks(StringBuilder log)
        {
            var source = new CancellationTokenSource();
            source.Token.Register(() => log.Append("one "));
            var second = source.Token.Register(() => log.Append("two "));
            source.Token.Register(state => log.Append(state).Append(' '), "three");
            source.Token.Register(() => throw new Own("x"));
            source.Token.Register(() => throw new Own("y"));
            log.Append(second.Unregister()).Append(' ').Append(second.Unregister()).Append("; ");
            try
            {
                source.Cancel();
            }
            catch (AggregateException exception)
            {
                log.Append(Describe(exception)).Append("; ");
            }

            source.Cancel();
            source.Token.Register(() => log.Append("late; "));
            log.Append(CancellationToken.None.CanBeCanceled).Append(' ').Append(source.Token.CanBeCanceled).Append("; ");
            await Task.CompletedTask;
        }

        private static async Task LinkedTokens(StringBuilder log)
        {
            using var one = new CancellationTokenSource();
            using var two = new CancellationTokenSource();
            using var both = CancellationTokenSource.CreateLinkedTokenSource(one.Token, two.Token);
            var gone = CancellationTokenSource.CreateLinkedTokenSource(one.Token, default);
            gone.Dispose();
            log.Append(both.IsCancellationRequested).Append(' ');
            two.Cancel();
            log.Append(both.IsCancellationRequested).Append(' ').Append(one.IsCancellationRequested).Append("; ");
            one.Cancel();
            await Task.Delay(-1, both.Token);
        }

        private static async Task CancelAfter(StringBuilder log)
        {
            using var source = new CancellationTokenSource();
            source.CancelAfter(100_000);
            source.CancelAfter(10);
            await Ended(Task.Delay(-1, source.Token));
            log.Append(source.IsCancellationRequested).Append("; ");
            using var never = new CancellationTokenSource(10);
            never.CancelAfter(-1);
            await Task.Delay(50);
            log.Append(never.IsCancellationRequested).Append("; ");
        }

        // Runs what is posted one after the other, on the thread that calls RunAll.
        private sealed class Queue : SynchronizationContext
        {
            private readonly Queue<(SendOrPostCallback Callback, object? State)> _posted = new Queue<(SendOrPostCallback Callback, object? State)>();
            private readonly Turn _turn = new Turn();
            private int _open;

            public int Posted { get; private set; }

            public override void Post(SendOrPostCallback d, object? state)
            {
                _turn.Wait();
                _posted.Enqueue((d, state));
                Posted++;
                _turn.Set();
            }

            public override void OperationStarted() => Interlocked.Add(ref _open, 1);

            public override void OperationCompleted() => Interlocked.Add(ref _open, -1);

            public void RunUntil(Func<bool> isOver)
            {
                var before = Current;
                SetSynchronizationContext(this);
                try
                {
                    while (!isOver() || Volatile.Read(ref _open) != 0)
                    {
                        _turn.Wait();
                        var has = _posted.Count != 0;
                        var (callback, state) = has ? _posted.Dequeue() : default;
                        _turn.Set();
                        callback?.Invoke(state);
                    }
                }
                finally
                {
                    SetSynchronizationContext(before);
                }
            }
        }

        private static Task Context(StringBuilder log)
        {
            var queue = new Queue();
            Task? work = null;
            async Task Work()
            {
                log.Append("in it ").Append(SynchronizationContext.Current == queue).Append("; ");
                await Task.Delay(1);
                log.Append("after Delay ").Append(SynchronizationContext.Current == queue).Append("; ");
                await Task.Run(() => log.Append("in the pool ").Append(SynchronizationContext.Current == queue).Append("; "));
                log.Append("after Run ").Append(SynchronizationContext.Current == queue).Append("; ");
                await Task.Delay(20).ConfigureAwait(false);
                log.Append("after ConfigureAwait ").Append(SynchronizationContext.Current == queue).Append("; ");
            }

            queue.Post(_ => work = Work(), null);
            queue.RunUntil(() => work is { IsCompleted: true });
            log.Append("posted ").Append(queue.Posted).Append("; ");
            return work!;
        }

        private static Task AsyncVoid(StringBuilder log)
        {
            var queue = new Queue();
            async void Handler(bool fails)
            {
                log.Append("handler; ");
                await Task.Delay(1);
                log.Append("its end; ");
                if (fails)
                    throw new Own("from async void");
            }

            queue.Post(_ => Handler(false), null);
            queue.RunUntil(() => queue.Posted > 0);
            queue.Post(_ => Handler(true), null);
            try
            {
                queue.RunUntil(() => queue.Posted > 4);
            }
            catch (Own exception)
            {
                log.Append("the loop gets ").Append(exception.Message).Append("; ");
            }

            return Task.CompletedTask;
        }

        private static async Task Tuples(StringBuilder log)
        {
            var (number, text) = await Later((5, "five"));
            (number, var other) = (number + 1, number);
            var named = (First: 1, Second: 2.5, Third: 'c');
            log.Append(number).Append(' ').Append(text).Append(' ').Append(other).Append(' ').Append(named.Second).Append(' ').Append(named).Append(' ').Append(named == (1, 2.5, 'c')).Append(' ')
                .Append((1, "a").Equals((1, "a"))).Append(' ').Append((1, "a").GetHashCode() == (1, "a").GetHashCode()).Append("; ");
            var dictionary = new Dictionary<(int, int), string> { [(1, 2)] = "one two", [(2, 1)] = "two one" };
            log.Append(dictionary[(2, 1)]).Append("; ");
        }

        private static async Task Generics(StringBuilder log)
        {
            log.Append(await Twice("ab", text => Later(text + text))).Append(' ').Append(await Twice(3, number => Later(number * number))).Append(' ')
                .Append((await Twice(new List<int> { 1 }, list => Task.Run(() =>
                {
                    list.Add(list.Count);
                    return list;
                }))).Count).Append("; ");
        }

        private static async Task<T> Twice<T>(T value, Func<T, Task<T>> what)
        {
            for (var i = 0; i < 2; i++)
                value = await what(value);
            return value;
        }

        // Far more levels than there are threads: each waits for the next with a thread of the pool.
        private static async Task WaitingInside(StringBuilder log)
        {
            static int Level(int depth) => depth == 0 ? 0 : Task.Run(() => Level(depth - 1)).Result + 1;
            log.Append(await Task.Run(() => Level(50))).Append("; ");
            // And for something that only another one of the pool can do.
            var gates = new TaskCompletionSource[6];
            var waiting = new Task[gates.Length];
            for (var i = 0; i < gates.Length; i++)
            {
                var gate = gates[i] = new TaskCompletionSource();
                waiting[i] = Task.Run(() => gate.Task.Wait());
            }

            await Task.Run(() =>
            {
                foreach (var gate in gates)
                    gate.SetResult();
            });
            await Task.WhenAll(waiting);
            log.Append("all freed; ");
        }

        private static Task ParallelFor(StringBuilder log)
        {
            var hits = new int[10_000];
            log.Append(Parallel.For(0, hits.Length, i => Interlocked.Add(ref hits[i], 1)).IsCompleted).Append(' ').Append(Count(hits, 1)).Append("; ");
            Parallel.For(0, hits.Length, new ParallelOptions { MaxDegreeOfParallelism = 1 }, i => hits[i] += i == 0 || hits[i - 1] == 2 ? 1 : 0);
            log.Append("in order when alone ").Append(Count(hits, 2)).Append("; ");
            Parallel.For(5, 5, i => log.Append("must not run; "));
            Parallel.For(7, 3, i => log.Append("must not run; "));
            long sum = 0;
            Parallel.For(long.MaxValue - 100, long.MaxValue, i => Interlocked.Add(ref sum, long.MaxValue - i));
            log.Append(sum).Append("; ");
            return Task.CompletedTask;
        }

        private static int Count(int[] numbers, int value)
        {
            var count = 0;
            foreach (var number in numbers)
                count += number == value ? 1 : 0;
            return count;
        }

        private static async Task ParallelNested(StringBuilder log)
        {
            var count = 0;
            Parallel.For(0, 12, i => Parallel.For(0, 12, j => Parallel.For(0, 12, k => Interlocked.Add(ref count, 1))));
            await Task.WhenAll(Task.Run(() => Parallel.For(0, 1000, i => Interlocked.Add(ref count, 1))), Task.Run(() => Parallel.For(0, 1000, i => Interlocked.Add(ref count, 1))));
            log.Append(count).Append("; ");
        }

        private static Task ParallelFailures(StringBuilder log)
        {
            try
            {
                Parallel.For(0, 100, i =>
                {
                    if (i == 50)
                        throw new Own("fifty");
                });
            }
            catch (AggregateException exception)
            {
                log.Append(Describe(exception)).Append("; ");
            }

            var ran = 0;
            Parallel.For(0, 100, i => Interlocked.Add(ref ran, 1));
            log.Append("the next loop runs ").Append(ran).Append("; ");
            return Task.CompletedTask;
        }

        private static Task ParallelCancelled(StringBuilder log)
        {
            using var source = new CancellationTokenSource();
            var ran = 0;
            try
            {
                Parallel.For(0, 1_000_000, new ParallelOptions { CancellationToken = source.Token }, i =>
                {
                    if (Interlocked.Add(ref ran, 1) == 10)
                        source.Cancel();
                });
            }
            catch (OperationCanceledException exception)
            {
                log.Append("its token ").Append(exception.CancellationToken == source.Token).Append(", before the end ").Append(ran < 1_000_000).Append("; ");
            }

            Parallel.For(0, 1, new ParallelOptions { CancellationToken = source.Token }, i => log.Append("must not run; "));
            return Task.CompletedTask;
        }

        private static Task ParallelOthers(StringBuilder log)
        {
            long sum = 0;
            Parallel.ForEach(new[] { 1, 2, 3 }, number => Interlocked.Add(ref sum, number));
            Parallel.ForEach(new List<string> { "a", "bb" }, text => Interlocked.Add(ref sum, text.Length * 10));
            Parallel.ForEach(Numbers(), number => Interlocked.Add(ref sum, number * 100));
            Parallel.Invoke(() => Interlocked.Add(ref sum, 10_000), () => Interlocked.Add(ref sum, 20_000));
            log.Append(sum).Append("; ");
            return Task.CompletedTask;
        }

        private static IEnumerable<int> Numbers()
        {
            for (var i = 1; i < 5; i++)
                yield return i;
        }

        private static async Task WrongArguments(StringBuilder log)
        {
            Func<object?>[] wrong =
            {
                () => Task.Run((Action)null!), () => Task.Delay(-2), () => Task.WhenAll((Task[])null!), () => Task.WhenAll(new Task[1]), () => Task.WhenAny(new Task[0]), () => Task.FromException(null!),
                () => Task.FromCanceled(default), () => Parallel.For(0, 1, (Action<int>)null!), () => new ParallelOptions { MaxDegreeOfParallelism = 0 }, () => new CancellationTokenSource(-2),
                () => Task.CompletedTask.Wait(-2), () => default(CancellationToken).Register(null!),
            };
            foreach (var what in wrong)
            {
                try
                {
                    what();
                    log.Append("nothing thrown ");
                }
                catch (Exception exception)
                {
                    log.Append(Describe(exception)).Append(' ');
                }
            }

            await Task.CompletedTask;
        }
    }
}
