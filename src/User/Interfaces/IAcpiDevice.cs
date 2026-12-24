using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// What the driver of a firmware's device may ask the ACPI subsystem (#67). The handle, which Device gives it, stands for its
    /// device alone. Calls run the firmware's code and can take seconds, so a driver makes them from a thread of its own.
    /// <see cref="Status.WouldBlock"/> while the subsystem starts, <see cref="Status.NotFound"/> when the device does not have the object, and
    /// <see cref="Status.WrongType"/> when its code failed or gave something else.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IAcpiDevice
    {
        public const ushort Protocol = 0x000F;

        /// <param name="index">The level for <see cref="AcpiValue.FanLimit"/>; otherwise 0.</param>
        [IpcMethod(1)]
        Status Read(AcpiValue what, byte index, out ulong value);

        /// <summary>A battery's <c>_BST</c>, its state as in <see cref="BatteryState"/>. What the firmware does not know of a battery is <see cref="AcpiObjects.Unknown"/>.</summary>
        [IpcMethod(2)]
        Status BatteryStatus(out uint state, out uint rate, out uint charge, out uint voltage);

        /// <summary>A battery's <c>_BIX</c>, or <c>_BIF</c> (without cycles). It has a serial number too, which is not passed on.</summary>
        [IpcMethod(3)]
        Status BatteryInformation(out uint unit, out uint design, out uint full, out uint warning, out uint low, out uint cycles, out string model,
            out string type, out string maker);

        /// <summary>
        /// Whether a thermal zone wants the fans of <paramref name="level"/> (<c>_AL0</c> to <c>_AL9</c>). A fan runs while any
        /// zone wants it at any level.
        /// </summary>
        [IpcMethod(4)]
        Status WantFans(byte level, bool on);

        /// <summary>
        /// An event device's (#69) interrupt came: runs the method that the firmware has for it. The driver names no method and no line.
        /// <see cref="Status.NotFound"/> when the device is no event device, or the interrupt has no method.
        /// </summary>
        /// <param name="interrupt">Which of the device's interrupts, counted as its resources are.</param>
        [IpcMethod(5)]
        Status HandleEvent(byte interrupt);
    }
}
