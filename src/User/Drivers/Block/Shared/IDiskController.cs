#nullable enable
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Block
{
    /// <summary>A controller with disks behind it (#70), for <see cref="DiskControllerDriver"/>.</summary>
    internal interface IDiskController
    {
        /// <summary>
        /// Resets the controller and finds its disks, which can take as long as they take to spin up: called on a thread of its own.
        /// </summary>
        Status FindDisks(List<IDisk> disks);

        /// <summary>
        /// On the same thread afterwards (#72): waits until disks went, which are then in <paramref name="gone"/>, or came, in
        /// <paramref name="found"/>. Calling it again says that nothing uses those that went any more: only then does the controller
        /// give their memory to what took their place. <see cref="Status.NotImplemented"/> when its disks never change,
        /// <see cref="Status.DeviceRemoved"/> once cancelled.
        /// </summary>
        Status WaitForChanges(List<IDisk> gone, List<IDisk> found);

        /// <summary>The number of the slot that <paramref name="disk"/> can be taken out of by itself (#72), or -1.</summary>
        int SlotOf(IDisk disk);

        /// <summary>Has a disk that nobody uses any more get ready to be taken out (#72); it is not used again until it was.</summary>
        void PowerOff(IDisk disk);

        /// <summary>
        /// The machine is going to sleep (#109): what is under way ends, and once this returns nothing touches the controller until <see cref="Resume"/>. What is
        /// asked for in between waits.
        /// </summary>
        void Suspend();

        /// <summary>
        /// On the same thread, for a controller that forgot everything: sets it up again, and goes on. A disk that is not the one from before, or does not
        /// answer, refuses what is asked of it, and is one that went.
        /// </summary>
        void Resume();

        /// <summary>Ends whatever waits for the controller, and has it wait no more. Needs no lock.</summary>
        void Cancel();

        /// <summary>
        /// After <see cref="Cancel"/>, once no request and no <see cref="FindDisks"/> runs: with the controller still there, it uses
        /// none of the driver's memory once this returns.
        /// </summary>
        void Stop(bool surprise);
    }
}
