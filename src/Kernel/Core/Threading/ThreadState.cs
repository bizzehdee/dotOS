namespace DotKernel.Core.Threading
{
    internal enum ThreadState
    {
        /// <summary>Created, or waiting in the ready queue.</summary>
        Ready,

        /// <summary>On a CPU.</summary>
        Running,

        /// <summary>Returned from its start function; its stack is freed by the next thread to run.</summary>
        Exited,
    }
}
