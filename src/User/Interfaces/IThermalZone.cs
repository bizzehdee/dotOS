using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>The highest limit a thermal zone has reached (#67).</summary>
    public enum ThermalState : byte
    {
        Normal = 0,

        /// <summary>The processors should be slowed.</summary>
        Passive = 1,

        /// <summary>The machine should sleep, saving its memory.</summary>
        Hot = 2,

        /// <summary>The machine should be shut down.</summary>
        Critical = 3,

        /// <summary>The temperature cannot be read, so every fan runs.</summary>
        Unknown = 4,
    }

    /// <summary>A thermal zone (#67), as its driver last read it.</summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IThermalZone
    {
        public const ushort Protocol = 0x0013;

        /// <summary><see cref="Status.WouldBlock"/> until it was read. Temperatures are in tenths of a kelvin; 0 is none.</summary>
        /// <param name="fanLevels">How many levels of fans run.</param>
        [IpcMethod(1)]
        Status Read(out ThermalState state, out uint temperature, out uint passive, out uint hot, out uint critical, out byte fanLevels);

        /// <summary>
        /// Signals <paramref name="changed"/> whenever <see cref="Read"/> would give something else (#79). One for each session; with more than
        /// four of them the oldest is forgotten.
        /// </summary>
        [IpcMethod(2)]
        Status Watch(Notification changed);
    }
}
