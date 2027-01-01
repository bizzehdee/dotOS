using System.Threading;
using System.Threading.Tasks;
using Internal.Runtime.Threading;

namespace System.Runtime.CompilerServices
{
    /// <summary>What the compiler makes of an <c>async</c> method: a struct with its variables and where it is.</summary>
    public interface IAsyncStateMachine
    {
        void MoveNext();

        void SetStateMachine(IAsyncStateMachine stateMachine);
    }

    [AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
    public class StateMachineAttribute : Attribute
    {
        public StateMachineAttribute(Type stateMachineType) => StateMachineType = stateMachineType;

        public Type StateMachineType { get; }
    }

    [AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
    public sealed class AsyncStateMachineAttribute : StateMachineAttribute
    {
        public AsyncStateMachineAttribute(Type stateMachineType) : base(stateMachineType)
        {
        }
    }

    /// <summary>The task of an <c>async</c> method that has waited at least once, with the method's state, which until then was on the stack (#231).</summary>
    internal sealed class AsyncTask<TResult, TStateMachine> : Task<TResult>
        where TStateMachine : IAsyncStateMachine
    {
        public TStateMachine StateMachine;

        public AsyncTask() => MoveNext = Go;

        public Action MoveNext { get; }

        private void Go() => StateMachine.MoveNext();
    }

    /// <summary>The compiler's names: how an <c>async</c> method that gives a <see cref="Task{TResult}"/> begins, waits and ends.</summary>
    public struct AsyncTaskMethodBuilder<TResult>
    {
        private Task<TResult> _task;

        public static AsyncTaskMethodBuilder<TResult> Create() => default;

        public Task<TResult> Task => _task ??= new Task<TResult>();

        public void Start<TStateMachine>(ref TStateMachine stateMachine)
            where TStateMachine : IAsyncStateMachine => Begin(ref stateMachine);

        // A context that the method sets before its first await is not its caller's.
        internal static void Begin<TStateMachine>(ref TStateMachine stateMachine)
            where TStateMachine : IAsyncStateMachine
        {
            var context = SynchronizationContext.Current;
            try
            {
                stateMachine.MoveNext();
            }
            finally
            {
                if (SynchronizationContext.Current != context)
                    SynchronizationContext.SetSynchronizationContext(context);
            }
        }

        public void SetStateMachine(IAsyncStateMachine stateMachine)
        {
        }

        public void SetResult(TResult result)
        {
            if (_task == null)
                _task = new Task<TResult>(result);
            else
                _task.TrySucceed(result);
        }

        public void SetException(Exception exception)
        {
            if (exception is OperationCanceledException)
                Task.TryCancel(exception);
            else
                Task.TryFail(exception);
        }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion
            where TStateMachine : IAsyncStateMachine => awaiter.OnCompleted(Keep(ref stateMachine));

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion
            where TStateMachine : IAsyncStateMachine => awaiter.UnsafeOnCompleted(Keep(ref stateMachine));

        // This builder is a part of the state machine: it has to know the task before the whole is copied into that.
        private Action Keep<TStateMachine>(ref TStateMachine stateMachine)
            where TStateMachine : IAsyncStateMachine
        {
            if (_task is AsyncTask<TResult, TStateMachine> kept)
                return kept.MoveNext;
            var task = new AsyncTask<TResult, TStateMachine>();
            _task = task;
            task.StateMachine = stateMachine;
            return task.MoveNext;
        }
    }

    public struct AsyncTaskMethodBuilder
    {
        private AsyncTaskMethodBuilder<Nothing> _builder;

        public static AsyncTaskMethodBuilder Create() => default;

        public Task Task => _builder.Task;

        public void Start<TStateMachine>(ref TStateMachine stateMachine)
            where TStateMachine : IAsyncStateMachine => AsyncTaskMethodBuilder<Nothing>.Begin(ref stateMachine);

        public void SetStateMachine(IAsyncStateMachine stateMachine)
        {
        }

        public void SetResult() => _builder.SetResult(default);

        public void SetException(Exception exception) => _builder.SetException(exception);

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion
            where TStateMachine : IAsyncStateMachine => _builder.AwaitOnCompleted(ref awaiter, ref stateMachine);

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion
            where TStateMachine : IAsyncStateMachine => _builder.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
    }

    /// <summary><c>async void</c>: nobody can wait for it, so what it throws ends the program.</summary>
    public struct AsyncVoidMethodBuilder
    {
        private AsyncTaskMethodBuilder<Nothing> _builder;
        private SynchronizationContext _context;

        public static AsyncVoidMethodBuilder Create()
        {
            var context = SynchronizationContext.Current;
            context?.OperationStarted();
            return new AsyncVoidMethodBuilder { _context = context };
        }

        public void Start<TStateMachine>(ref TStateMachine stateMachine)
            where TStateMachine : IAsyncStateMachine => AsyncTaskMethodBuilder<Nothing>.Begin(ref stateMachine);

        public void SetStateMachine(IAsyncStateMachine stateMachine)
        {
        }

        public void SetResult()
        {
            _builder.SetResult(default);
            _context?.OperationCompleted();
        }

        public void SetException(Exception exception)
        {
            if (_context == null)
            {
                Pool.Queue(new Thrown(exception));
                return;
            }

            _context.Post(static thrown => throw (Exception)thrown, exception);
            _context.OperationCompleted();
        }

        public void AwaitOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : INotifyCompletion
            where TStateMachine : IAsyncStateMachine => _builder.AwaitOnCompleted(ref awaiter, ref stateMachine);

        public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(ref TAwaiter awaiter, ref TStateMachine stateMachine)
            where TAwaiter : ICriticalNotifyCompletion
            where TStateMachine : IAsyncStateMachine => _builder.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);

        private sealed class Thrown : Work
        {
            private readonly Exception _exception;

            public Thrown(Exception exception) => _exception = exception;

            internal override void Execute() => throw _exception;
        }
    }
}
