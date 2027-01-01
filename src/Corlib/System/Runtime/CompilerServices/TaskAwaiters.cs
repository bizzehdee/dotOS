using System.Threading;
using System.Threading.Tasks;
using Internal.Runtime.Threading;

namespace System.Runtime.CompilerServices
{
    public interface INotifyCompletion
    {
        void OnCompleted(Action continuation);
    }

    public interface ICriticalNotifyCompletion : INotifyCompletion
    {
        void UnsafeOnCompleted(Action continuation);
    }

    /// <summary>What <c>await</c> uses of a <see cref="Task"/> (#231). The names are the compiler's.</summary>
    public readonly struct TaskAwaiter : ICriticalNotifyCompletion
    {
        private readonly Task _task;

        internal TaskAwaiter(Task task) => _task = task;

        public bool IsCompleted => _task.IsCompleted;

        public void OnCompleted(Action continuation) => _task.GoOnWith(continuation, true);

        public void UnsafeOnCompleted(Action continuation) => _task.GoOnWith(continuation, true);

        public void GetResult() => _task.ThrowForAwait();
    }

    public readonly struct TaskAwaiter<TResult> : ICriticalNotifyCompletion
    {
        private readonly Task<TResult> _task;

        internal TaskAwaiter(Task<TResult> task) => _task = task;

        public bool IsCompleted => _task.IsCompleted;

        public void OnCompleted(Action continuation) => _task.GoOnWith(continuation, true);

        public void UnsafeOnCompleted(Action continuation) => _task.GoOnWith(continuation, true);

        public TResult GetResult() => _task.ResultForAwait;
    }

    public readonly struct ConfiguredTaskAwaitable
    {
        private readonly ConfiguredTaskAwaiter _awaiter;

        internal ConfiguredTaskAwaitable(Task task, bool inContext) => _awaiter = new ConfiguredTaskAwaiter(task, inContext);

        public ConfiguredTaskAwaiter GetAwaiter() => _awaiter;

        public readonly struct ConfiguredTaskAwaiter : ICriticalNotifyCompletion
        {
            private readonly Task _task;
            private readonly bool _inContext;

            internal ConfiguredTaskAwaiter(Task task, bool inContext)
            {
                _task = task;
                _inContext = inContext;
            }

            public bool IsCompleted => _task.IsCompleted;

            public void OnCompleted(Action continuation) => _task.GoOnWith(continuation, _inContext);

            public void UnsafeOnCompleted(Action continuation) => _task.GoOnWith(continuation, _inContext);

            public void GetResult() => _task.ThrowForAwait();
        }
    }

    public readonly struct ConfiguredTaskAwaitable<TResult>
    {
        private readonly ConfiguredTaskAwaiter _awaiter;

        internal ConfiguredTaskAwaitable(Task<TResult> task, bool inContext) => _awaiter = new ConfiguredTaskAwaiter(task, inContext);

        public ConfiguredTaskAwaiter GetAwaiter() => _awaiter;

        public readonly struct ConfiguredTaskAwaiter : ICriticalNotifyCompletion
        {
            private readonly Task<TResult> _task;
            private readonly bool _inContext;

            internal ConfiguredTaskAwaiter(Task<TResult> task, bool inContext)
            {
                _task = task;
                _inContext = inContext;
            }

            public bool IsCompleted => _task.IsCompleted;

            public void OnCompleted(Action continuation) => _task.GoOnWith(continuation, _inContext);

            public void UnsafeOnCompleted(Action continuation) => _task.GoOnWith(continuation, _inContext);

            public TResult GetResult() => _task.ResultForAwait;
        }
    }

    /// <summary>What <see cref="Task.Yield"/> gives: the method goes on later, after others.</summary>
    public readonly struct YieldAwaitable
    {
        public YieldAwaiter GetAwaiter() => default;

        public readonly struct YieldAwaiter : ICriticalNotifyCompletion
        {
            public bool IsCompleted => false;

            public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

            public void UnsafeOnCompleted(Action continuation)
            {
                var context = SynchronizationContext.Current;
                new Task.ActionContinuation(continuation, context).Hand();
            }

            public void GetResult()
            {
            }
        }
    }
}
