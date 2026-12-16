namespace DotKernel.Hal.Contracts
{
    /// <summary>How the kernel ends QEMU for automated tests.</summary>
    internal enum EmulatorExit
    {
        /// <summary>QEMU exits with status 33.</summary>
        Success,

        /// <summary>QEMU exits with status 35.</summary>
        Failure,
    }
}
