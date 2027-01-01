namespace System.Threading.Tasks
{
    /// <summary>A task that its owner completes (#231).</summary>
    public class TaskCompletionSource<TResult>
    {
        public TaskCompletionSource() : this(TaskCreationOptions.None)
        {
        }

        public TaskCompletionSource(TaskCreationOptions creationOptions) => Task = new Task<TResult>((int)TaskStatus.WaitingForActivation, creationOptions);

        public Task<TResult> Task { get; }

        public bool TrySetResult(TResult result) => Task.TrySucceed(result);

        public void SetResult(TResult result) => OrThrow(TrySetResult(result));

        public bool TrySetException(Exception exception) => Task.TryFail(exception ?? throw new ArgumentNullException(nameof(exception)));

        public void SetException(Exception exception) => OrThrow(TrySetException(exception));

        public bool TrySetCanceled() => TrySetCanceled(default);

        public bool TrySetCanceled(CancellationToken cancellationToken) => Task.TryCancel(new TaskCanceledException(null, null, cancellationToken));

        public void SetCanceled() => OrThrow(TrySetCanceled());

        public void SetCanceled(CancellationToken cancellationToken) => OrThrow(TrySetCanceled(cancellationToken));

        private static void OrThrow(bool isDone)
        {
            if (!isDone)
                throw new InvalidOperationException("the task is completed already");
        }
    }

    public class TaskCompletionSource
    {
        private readonly TaskCompletionSource<Nothing> _source;

        public TaskCompletionSource() : this(TaskCreationOptions.None)
        {
        }

        public TaskCompletionSource(TaskCreationOptions creationOptions) => _source = new TaskCompletionSource<Nothing>(creationOptions);

        public Task Task => _source.Task;

        public bool TrySetResult() => _source.TrySetResult(default);

        public void SetResult() => _source.SetResult(default);

        public bool TrySetException(Exception exception) => _source.TrySetException(exception);

        public void SetException(Exception exception) => _source.SetException(exception);

        public bool TrySetCanceled() => _source.TrySetCanceled();

        public bool TrySetCanceled(CancellationToken cancellationToken) => _source.TrySetCanceled(cancellationToken);

        public void SetCanceled() => _source.SetCanceled();

        public void SetCanceled(CancellationToken cancellationToken) => _source.SetCanceled(cancellationToken);
    }
}
