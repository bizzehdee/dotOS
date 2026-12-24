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
    }
}
