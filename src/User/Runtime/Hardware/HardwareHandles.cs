using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Hardware
{
    /// <summary>
    /// A capability to a range of device registers (#53, kernel #54), carved from the hardware root. Map it with
    /// <see cref="RegisterWindow"/>.
    /// </summary>
    public readonly struct MmioRegion
    {
        public MmioRegion(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>Its size in pages, from CapInfo; 0 when the handle names no MMIO region.</summary>
        public ulong Pages => Syscalls.CapInfo(Handle, out var info) == Status.Ok && (ObjectType)(info & 0xFF) == ObjectType.MmioRegion ? info >> 32 : 0;

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>A capability to a range of x86 I/O ports (#53, kernel #54), carved from the hardware root.</summary>
    public readonly struct IoPortRange
    {
        public IoPortRange(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>
        /// Its first port and how many it holds, from CapInfo; false when the handle names no port range.
        /// </summary>
        public bool TryDescribe(out ushort first, out uint count)
        {
            first = 0;
            count = 0;
            if (Syscalls.CapInfo(Handle, out var info) != Status.Ok || (ObjectType)(info & 0xFF) != ObjectType.IoPortRange)
                return false;
            first = (ushort)(info >> 32);
            count = (uint)((info >> 48) & 0xFFFF) + 1;
            return true;
        }

        /// <summary>Opens its ports to this process, for as long as this capability stays here.</summary>
        public Status Open() => Syscalls.IoPortGrant(Handle);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>A capability to one interrupt (#53, kernel #36 and #54): a wired line, or an MSI.</summary>
    public readonly struct IrqHandler
    {
        public IrqHandler(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>Signals <paramref name="bits"/> of <paramref name="notification"/> on each interrupt.</summary>
        public Status Bind(Ipc.Notification notification, ulong bits) => Syscalls.IrqBind(Handle, notification.Handle, bits);

        /// <summary>Unmasks a wired line after its device was serviced; nothing for an MSI.</summary>
        public Status Acknowledge() => Syscalls.IrqAck(Handle);

        public Status Close() => Syscalls.CapClose(Handle);
    }

    /// <summary>
    /// A capability to one device's allowance (#53): DMA memory and MSIs for that device, within its limits, without the
    /// hardware root.
    /// </summary>
    public readonly unsafe struct DeviceGrant
    {
        public DeviceGrant(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>A new MSI for the grant's device: its handler, and the address and data the device must write.</summary>
        public Status CreateMsi(out IrqHandler handler, out ulong address, out uint data)
        {
            var info = default(MsiInfo);
            var status = Syscalls.MsiConfigure(Handle, 0, &info);
            handler = new IrqHandler(status == Status.Ok ? info.Handle : 0);
            address = status == Status.Ok ? info.Address : 0;
            data = status == Status.Ok ? (uint)info.Data : 0;
            return status;
        }

        public Status Close() => Syscalls.CapClose(Handle);
    }
}
