namespace System.Threading
{
    public delegate void SendOrPostCallback(object state);

    /// <summary>Where a method goes on after an <c>await</c> (#231): an app's thread has one, others none, which then go on in the pool.</summary>
    public class SynchronizationContext
    {
        [ThreadStatic]
        private static SynchronizationContext t_current;

        public static SynchronizationContext Current => t_current;

        public static void SetSynchronizationContext(SynchronizationContext syncContext) => t_current = syncContext;

        /// <summary>Runs it soon.</summary>
        public virtual void Post(SendOrPostCallback d, object state) => Internal.Runtime.Threading.Pool.Queue(new Posted(d, state));

        /// <summary>Runs it before it returns.</summary>
        public virtual void Send(SendOrPostCallback d, object state) => d(state);

        /// <summary>An <c>async void</c> method begins,</summary>
        public virtual void OperationStarted()
        {
        }

        /// <summary>and has ended.</summary>
        public virtual void OperationCompleted()
        {
        }

        public virtual SynchronizationContext CreateCopy() => new SynchronizationContext();

        private sealed class Posted : Internal.Runtime.Threading.Work
        {
            private readonly SendOrPostCallback _callback;
            private readonly object _state;

            public Posted(SendOrPostCallback callback, object state)
            {
                _callback = callback;
                _state = state;
            }

            internal override void Execute() => _callback(_state);
        }
    }
}
