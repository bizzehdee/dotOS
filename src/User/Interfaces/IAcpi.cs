using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The ACPI subsystem (M10 #62, plan §15): the firmware's tables, their AML loaded into a namespace, whose devices it
    /// reports to Device (#65). It holds no hardware; Init calls with <see cref="InitBadge"/> and nobody else has a
    /// capability; drivers ask on another endpoint (<see cref="IAcpiDevice"/>).
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IAcpi
    {
        public const ushort Protocol = 0x000E;

        /// <summary>Init's badge; only Init may hand over the tables.</summary>
        public const ulong InitBadge = 1;

        /// <summary>The Power subsystem's (#68), which may ask only about sleep.</summary>
        public const ulong PowerBadge = 2;

        /// <summary>
        /// Init only, once: the kernel's copy of the ACPI tables, moved to the subsystem. It returns at once; loading and the
        /// firmware's initialisation methods, which may sleep, go on after it.
        /// </summary>
        [IpcMethod(1)]
        Status UseTables(MemoryObject tables);

        /// <summary>
        /// What there is once the firmware is initialised: its devices, and what failed on the way (parts of tables,
        /// methods), which the log names. <see cref="Status.WouldBlock"/> until then.
        /// </summary>
        [IpcMethod(2)]
        Status Summary(out uint devices, out uint problems);

        /// <summary>
        /// Init only (#65): Device, with <see cref="ServiceRoles.Firmware"/>. Every device is reported to it once the firmware is
        /// initialised, and again after each call, which Init makes when Device was restarted. Device keeps what it has already.
        /// </summary>
        [IpcMethod(3)]
        Status UseDevices(Endpoint devices);

        /// <summary>
        /// Power (#68): what the sleep-type bits of the PM1a and PM1b control registers take for S1 to S5, where S5 turns the machine off.
        /// <see cref="Status.NotFound"/> when the firmware does not offer the state, <see cref="Status.WouldBlock"/> until it is initialised.
        /// </summary>
        [IpcMethod(4)]
        Status SleepType(byte state, out byte typeA, out byte typeB);

        /// <summary>
        /// Power (#68): runs the firmware's methods that come before the registers are written. It can take seconds. <see cref="Status.WrongType"/>
        /// when one failed.
        /// </summary>
        [IpcMethod(5)]
        Status PrepareForSleep(byte state);

        /// <summary>Power (#68): the same after waking, or when the machine did not sleep after all.</summary>
        [IpcMethod(6)]
        Status Woke(byte state);
    }
}
