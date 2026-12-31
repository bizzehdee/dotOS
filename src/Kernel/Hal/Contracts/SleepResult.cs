namespace DotKernel.Hal.Contracts
{
    /// <summary>What came of suspending the machine to memory (#109).</summary>
    internal enum SleepResult
    {
        /// <summary>It slept, and is awake again.</summary>
        Woken,

        /// <summary>This machine, or the kernel on it, has no such way.</summary>
        NotPossible,

        /// <summary>The platform took no notice; everything is as before.</summary>
        DidNotSleep,
    }
}
