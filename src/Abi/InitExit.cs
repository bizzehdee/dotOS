namespace DotKernel.Abi
{
    /// <summary>What Init's exit code tells the kernel (#58).</summary>
    public static class InitExit
    {
        /// <summary>
        /// The core of the system was lost (Process ended, or Name could not be kept running): the kernel restarts the
        /// machine, as it does when Init itself dies.
        /// </summary>
        public const ulong CoreLoss = 3;
    }
}
