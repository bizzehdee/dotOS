using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
    /// <summary>
    /// The Name subsystem (#48, plan §2): services register an endpoint under a flat dotted name (<see cref="ServiceName"/>)
    /// and anyone looks it up. A name belongs to the badge of the Name capability that registered it first: only that
    /// badge may replace or unregister it. Init gives each component a Name capability with a badge of its own.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface INameService
    {
        /// <summary>The protocol number on the wire (docs/toolchain.md, "IPC protocols").</summary>
        public const ushort Protocol = 0x0001;

        /// <summary>
        /// Registers <paramref name="service"/> under <paramref name="name"/>, or replaces this caller's own entry. The
        /// capability must be an endpoint with Send and Transfer; Name keeps it narrowed to those two, so it needs Duplicate
        /// as well when it carries more. <see cref="Status.AlreadyExists"/> when another badge holds the name,
        /// <see cref="Status.MissingRights"/> for an unbadged caller or a capability Name cannot keep,
        /// <see cref="Status.InvalidArgument"/> for an invalid name, <see cref="Status.QuotaExceeded"/> past the limits.
        /// </summary>
        [IpcMethod(1)]
        Status Register(string name, Endpoint service);

        /// <summary>A copy of the capability registered under <paramref name="name"/> (Send and Transfer), or <see cref="Status.NotFound"/>.</summary>
        [IpcMethod(2)]
        Status Lookup(string name, out Endpoint service);

        /// <summary>Removes the caller's own entry: <see cref="Status.MissingRights"/> when another badge holds it, <see cref="Status.NotFound"/> when none does.</summary>
        [IpcMethod(3)]
        Status Unregister(string name);

        /// <summary>
        /// A new identity (#49): a Send and Transfer capability to Name with a badge no one else holds, which owns the names
        /// registered through it. For delegators only (<see cref="NameBadges"/>): <see cref="Status.MissingRights"/>
        /// otherwise. ApiNative gives one to each app it starts.
        /// </summary>
        [IpcMethod(4)]
        Status NewIdentity(out Endpoint identity);
    }
}
