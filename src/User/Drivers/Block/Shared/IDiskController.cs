#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;

namespace DotKernel.Drivers.Block
{
    /// <summary>A controller with disks behind it (#70), for <see cref="DiskControllerDriver"/>.</summary>
    internal interface IDiskController
    {
        /// <summary>
        /// Resets the controller and finds its disks, which can take as long as they take to spin up: called on a thread of its own.
        /// </summary>
        Status FindDisks(List<IDisk> disks);

        /// <summary>Ends whatever waits for the controller, and has it wait no more. Needs no lock.</summary>
        void Cancel();

        /// <summary>
        /// After <see cref="Cancel"/>, once no request and no <see cref="FindDisks"/> runs: with the controller still there, it uses
        /// none of the driver's memory once this returns.
        /// </summary>
        void Stop(bool surprise);
    }
}
