#nullable enable
namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>The Embedded Controller's two registers and the time (#64): the subsystem gives the real ones, the host tests a simulated controller.</summary>
    internal interface IControllerRegisters
    {
        ulong Nanoseconds { get; }

        /// <summary>Reads the status register, or the data register. False when the access was not done.</summary>
        bool TryRead(bool status, out byte value);

        /// <summary>Writes the command register, or the data register.</summary>
        bool TryWrite(bool command, byte value);

        /// <summary>
        /// Before a command, where the firmware uses the controller too (#66): false while it does. Each success is followed by one
        /// <see cref="GiveLock"/>.
        /// </summary>
        bool TryTakeLock();

        void GiveLock();

        /// <summary>Lets time pass between two looks at the status, <paramref name="waited"/> nanoseconds after the first.</summary>
        void Pause(ulong waited);
    }
}
