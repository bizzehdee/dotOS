namespace DotOS.Tests
{
    public static partial class TaskCheck
    {
        /// <summary>What .NET writes.</summary>
        public const string Expected = """
            completed at once: 5; done/5/none; done/5/none; failed/7/all of at once; end
            order of an async method: begins; back in the caller; open/1/none; goes on; after; end
            results: 7; text; 5; 9; action; async action; end
            await in a loop: -3844175543823037476 5298737822063312141 0,10,20,30,40,; end
            await in try, catch and finally: try; catch; finally; again x; end
            failure: failed/7/all of later; later; later; out of it: in the pool
            failure before the first await: nothing thrown yet; out of it: at once
            wait for a failure: all of wait; all of result; awaiter; end
            cancelled by its token: cancelled/6/none; True; all of task cancelled; out of it: cancelled
            cancelled without a token: failed/7/all of cancelled; cancelled/6/none; cancelled/6/none; out of it: cancelled
            cancelled before it began: cancelled/6/none; cancelled/6/none; cancelled/6/none; out of it: task cancelled
            WhenAll: 1 2 3 b done/5/none; end
            WhenAll with failures: failed/7/all of one two; out of it: one
            WhenAll with mixtures: done/5/none failed/7/all of f cancelled/6/none failed/7/all of f failed/7/all of f f failed/7/all of f cancelled/6/none failed/7/all of f cancelled/6/none failed/7/all of f failed/7/all of f f failed/7/all of f failed/7/all of f f failed/7/all of f f f failed/7/all of f f failed/7/all of f failed/7/all of f f failed/7/all of f cancelled/6/none failed/7/all of f cancelled/6/none failed/7/all of f failed/7/all of f f failed/7/all of f cancelled/6/none failed/7/all of f cancelled/6/none end
            WhenAny: 4; failed/7/all of any; open/1/none; 6; end
            completion sources: open/1/none; True False False first; twice is invalid; cancelled/6/none; out of it: set
            several continuations: open/1/none; 0 10 20 30 end
            ContinueWith: 4; failed/7/all of seen; out of it: in the continuation
            deep recursion: 2000; 200; end
            long chain: 20001; end
            Delay: 0 100 200 300 end
            Delay cancelled: open/1/none; cancelled/6/none cancelled/6/none; out of it: task cancelled
            waiting with a limit: False False True; its token: True; end
            WaitAsync: 8; cancelled/6/none open/1/none; out of it: task cancelled
            WaitAll: out of it: all of a b
            token callbacks: True False; three one all of y x; late; False True; end
            linked tokens: False True False; out of it: task cancelled
            CancelAfter: True; False; end
            context: in it True; after Delay True; in the pool False; after Run True; after ConfigureAwait False; posted 3; end
            async void: handler; handler; its end; its end; end
            tuples: 6 five 5 2.5 (1, 2.5, c) True True True; two one; end
            generics: abababab 81 3; end
            waiting inside the pool: 50; all freed; end
            Parallel.For: True 10000; in order when alone 10000; 5050; end
            Parallel.For in itself: 3728; end
            Parallel failures: all of fifty; the next loop runs 100; end
            Parallel cancelled: its token True, before the end True; out of it: cancelled
            Parallel.ForEach and Invoke: 31036; end
            wrong arguments: null out of range null argument argument null out of range null out of range out of range out of range null end

            """;
    }
}
