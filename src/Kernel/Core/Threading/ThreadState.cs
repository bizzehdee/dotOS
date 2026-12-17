namespace DotKernel.Core.Threading
{
    internal enum ThreadState
    {
        /// <summary>Created, or waiting in a CPU's run queue.</summary>
        Ready,

        /// <summary>On a CPU.</summary>
        Running,

        /// <summary>Waiting for <c>Scheduler.Wake</c> (a join, a kernel wait).</summary>
        Blocked,

        /// <summary>Waiting for a time, in its CPU's timer queue.</summary>
        Sleeping,

        /// <summary>Returned from its start function; its stack is freed by the next thread to run on its CPU.</summary>
        Exited,
    }
}
