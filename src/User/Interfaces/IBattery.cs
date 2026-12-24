using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    [Flags]
    public enum BatteryState : byte
    {
        Idle = 0,
        Discharging = 1,
        Charging = 2,

        /// <summary>It is about to be empty.</summary>
        Critical = 4,
    }

    /// <summary>
    /// A battery's bay (#67), as its driver last read it. <see cref="Status.NotFound"/> while no battery is in it, <see cref="Status.WouldBlock"/>
    /// until it was read. What the firmware does not know is <see cref="Unknown"/>.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IBattery
    {
        public const ushort Protocol = 0x0011;

        public const uint Unknown = uint.MaxValue;

        /// <param name="charge">In mWh, or mAh (<see cref="Describe"/>); <paramref name="rate"/> in mW or mA.</param>
        /// <param name="voltage">In mV.</param>
        [IpcMethod(1)]
        Status Read(out BatteryState state, out uint charge, out uint rate, out uint voltage);

        /// <param name="isInAmperes">Whether charge and rate are in mAh and mA rather than mWh and mW.</param>
        /// <param name="full">What it holds now when full; <paramref name="design"/> what it held when new.</param>
        /// <param name="warning">The charge at which the user is to be warned, and <paramref name="low"/> that at which the machine is to be put away.</param>
        [IpcMethod(2)]
        Status Describe(out bool isInAmperes, out uint design, out uint full, out uint warning, out uint low, out uint cycles, out string model,
            out string type, out string maker);
    }
}
