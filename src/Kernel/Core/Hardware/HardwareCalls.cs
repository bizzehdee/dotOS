using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Ipc;
using DotKernel.Core.Mm;
using DotKernel.Core.Power;
using DotKernel.Core.Smp;
using DotKernel.Core.Threading;
using DotKernel.Hal.Contracts;

namespace DotKernel.Core.Hardware
{
    /// <summary>
    /// The hardware calls for drivers (#54, plan §7): HardwareCreate (75) carves MMIO regions, I/O port ranges, IRQ lines
    /// and device grants (#53) from the hardware root; MmioMap (63), DmaAlloc (64), DmaSync (65), IoPortGrant (62) and
    /// MsiConfigure (66) use them. DmaAlloc and MsiConfigure take the root or a device's grant.
    /// Every carving is checked by <see cref="HardwareRegistry"/>; only a holder of the root carves.
    /// </summary>
    internal static unsafe class HardwareCalls
    {
        private const Rights CarvedRights = Rights.Duplicate | Rights.Transfer | Rights.Revoke;
        private const Rights MemoryRights = Rights.Read | Rights.Write | Rights.Execute | Rights.Transfer | Rights.Revoke;
        private const ulong MaxDmaPages = MemoryObject.MaxPages;

        /// <summary>
        /// MachineStop(root, <see cref="MachineStopAction"/>, <see cref="MachineSleepType"/>) (#79): turns the machine off or restarts it, for a
        /// holder of the root that may carve from it. It returns only when it is refused.
        /// To suspend it (#109) all drivers have to be done with their devices. Ok is then that it slept and is awake again, WouldBlock that another CPU is
        /// still on, NotImplemented that this machine cannot, and DeviceError that it did not fall asleep.
        /// </summary>
        public static Status StopMachine(KernelThread self, ulong root, ulong action, ulong sleepType)
        {
            var status = self.Process.Capabilities.Lookup(root, ObjectType.HardwareRoot, Rights.Manage, out var rootObject, out _, out _);
            if (status != Status.Ok)
                return status;
            rootObject.Release();
            if (action is not (MachineStopAction.PowerOff or MachineStopAction.Restart or MachineStopAction.Suspend) || !MachineSleepType.IsValid(sleepType))
                return Status.InvalidArgument;
            if (action == MachineStopAction.Suspend)
                return Suspend(sleepType);
            if (action == MachineStopAction.PowerOff)
                KernelStop.PowerOff(sleepType);
            else
                KernelStop.Restart("as asked");
            return Status.Ok;
        }

        private static Status Suspend(ulong sleepType)
        {
            if (sleepType == MachineSleepType.None)
                return Status.InvalidArgument;
            if (Cpus.OnlineCount != 1)
                return Status.WouldBlock;
            var result = MachineSleep.Enter(MachineSleepType.A(sleepType), MachineSleepType.B(sleepType));
            return result == SleepResult.Woken ? Status.Ok : result == SleepResult.NotPossible ? Status.NotImplemented : Status.DeviceError;
        }

        /// <summary>
        /// MachineCpu(root, cpu, <see cref="MachineCpuAction"/>) (#101), for a holder of the root that may carve from it: stops a CPU or starts it again, and
        /// returns once it has. NotFound for a CPU there is not, AlreadyExists when it is so already, NotImplemented for the one that booted and on a
        /// machine that could not start one again, WouldBlock while another one changes, DeviceError when it does not come back.
        /// </summary>
        public static Status ChangeCpu(KernelThread self, ulong root, ulong cpu, ulong action, out ulong isOnline)
        {
            isOnline = 0;
            var status = self.Process.Capabilities.Lookup(root, ObjectType.HardwareRoot, Rights.Manage, out var rootObject, out _, out _);
            if (status != Status.Ok)
                return status;
            rootObject.Release();
            if (action > MachineCpuAction.BringBack)
                return Status.InvalidArgument;
            if (cpu >= (ulong)Cpus.Count)
                return Status.NotFound;
            var index = (int)cpu;
            var change = action == MachineCpuAction.TakeOffline ? Cpus.TakeOffline(index) : action == MachineCpuAction.BringBack ? Cpus.BringBack(index) : CpuChange.Done;
            isOnline = Cpus.IsOnline(index) ? 1u : 0;
            return change switch
            {
                CpuChange.Done => Status.Ok,
                CpuChange.AlreadySo => Status.AlreadyExists,
                CpuChange.NoSuchCpu => Status.NotFound,
                CpuChange.NotPossible => Status.NotImplemented,
                CpuChange.Busy => Status.WouldBlock,
                _ => Status.DeviceError,
            };
        }

        /// <summary>MachinePower(root, <see cref="PowerProfile"/>) (#102), for a holder of the root that may carve from it: every CPU goes by the profile.</summary>
        public static Status UsePowerProfile(KernelThread self, ulong root, ulong profile)
        {
            var status = self.Process.Capabilities.Lookup(root, ObjectType.HardwareRoot, Rights.Manage, out var rootObject, out _, out _);
            if (status != Status.Ok)
                return status;
            rootObject.Release();
            if (profile > (ulong)PowerProfile.Saver)
                return Status.InvalidArgument;
            CpuPower.Use((PowerProfile)profile);
            return Status.Ok;
        }

        /// <summary>HardwareCreate(root, kind, a, b, c): a new capability to what was carved, in the caller's table.</summary>
        [KernelAllocates]
        public static Status Create(KernelThread self, ulong root, ulong kind, ulong a, ulong b, ulong c, out ulong handle)
        {
            handle = 0;
            var table = self.Process.Capabilities;
            var status = table.Lookup(root, ObjectType.HardwareRoot, Rights.Manage, out var rootObject, out _, out _);
            if (status != Status.Ok)
                return status;
            rootObject.Release();

            KernelObject carved;
            Rights rights;
            switch ((HardwareKind)kind)
            {
                case HardwareKind.Mmio:
                    var region = MmioRegion.TryCreate(a, b);
                    carved = region;
                    rights = CarvedRights | Rights.Read | (region != null && !region.ReadOnly ? Rights.Write : Rights.None);
                    break;
                case HardwareKind.IoPorts:
                    if (!HalCpu.HasIoPorts)
                        return Status.NotImplemented;
                    carved = IoPortRange.TryCreate(a, b);
                    rights = CarvedRights | Rights.Read | Rights.Write;
                    break;
                case HardwareKind.Device:
                    if (a > uint.MaxValue || c > DeviceGrantLimits.MaxMsis)
                        return Status.InvalidArgument;
                    carved = DeviceGrant.TryCreate((uint)a, b, c);
                    rights = CarvedRights | Rights.Manage;
                    break;
                case HardwareKind.Firmware:
                    carved = FirmwareCopies.TryCopy(a, self.Process);
                    if (carved == null)
                        return Status.NotFound;
                    rights = Rights.Read | Rights.Transfer;
                    break;
                case HardwareKind.Irq:
                    // An edge says nothing about who raised it and does not repeat, so only a level-triggered line is shared (#65).
                    var shared = (c & IrqCarveFlags.Shared) != 0;
                    if (a > uint.MaxValue || b > 1 || (c & ~(IrqCarveFlags.ActiveLow | IrqCarveFlags.Shared)) != 0 || (shared && b == 0))
                        return Status.InvalidArgument;
                    var line = new IrqLine((uint)a, b == 1 ? IrqTrigger.Level : IrqTrigger.Edge,
                        (c & IrqCarveFlags.ActiveLow) != 0 ? IrqPolarity.ActiveLow : IrqPolarity.ActiveHigh);
                    carved = HalIrq.IsMsi(line.Number) ? null : IrqHandler.TryCarve(line, shared);
                    rights = CarvedRights | Rights.Bind;
                    break;
                case HardwareKind.Serial:
                    carved = SerialConsole.TryCarve();
                    rights = CarvedRights | Rights.Read | Rights.Write;
                    break;
                case HardwareKind.Regions:
                    carved = FirmwareRegions.TryCreate();
                    if (carved == null)
                        return Status.QuotaExceeded;
                    rights = CarvedRights | Rights.Read | Rights.Write;
                    break;
                default:
                    return Status.InvalidArgument;
            }

            if (carved == null)
                return Status.MissingRights;
            status = CapabilityTree.Grant(table, carved, rights, 0, out handle);
            carved.Release();
            return status;
        }

        /// <summary>MmioMap(region, address, flags): maps the region into the caller's space; flags bit 0 asks for write-combining.</summary>
        public static Status MmioMap(KernelThread self, ulong handle, ulong address, ulong flags)
        {
            if ((flags & ~MmioMapFlags.WriteCombining) != 0)
                return Status.InvalidArgument;
            var table = self.Process.Capabilities;
            var status = table.Lookup(handle, ObjectType.MmioRegion, Rights.Read, out var target, out var rights, out _);
            if (status != Status.Ok)
                return status;
            var region = (MmioRegion)target;
            status = CapabilityTree.Locate(table, handle, out var through);
            if (status == Status.Ok)
                status = region.Map(self.Space, address, (rights & Rights.Write) != 0, (flags & MmioMapFlags.WriteCombining) != 0, through);

            // Closed, revoked or moved while it was being mapped: whichever came first, the mapping goes with it.
            if (status == Status.Ok && !StillThere(table, handle, through))
            {
                region.Unmap(through);
                status = Status.InvalidHandle;
            }

            target.Release();
            return status;
        }

        /// <summary>DmaAlloc(root, pages, flags, info): contiguous zeroed memory the caller pays for; its handle and physical address in <see cref="DmaInfo"/>.</summary>
        [KernelAllocates]
        public static Status DmaAlloc(KernelThread self, ulong root, ulong pages, ulong flags, ulong infoAddress)
        {
            if (pages == 0 || pages > MaxDmaPages || (flags & ~DmaFlags.Below4GiB) != 0)
                return Status.InvalidArgument;
            var info = default(DmaInfo);
            var status = self.Space.CopyOut((byte*)&info, infoAddress, DmaInfo.Size);
            if (status != Status.Ok)
                return status;
            var table = self.Process.Capabilities;
            status = LookupAllowance(table, root, out var grant);
            if (status != Status.Ok)
                return status;
            if (grant != null && !grant.TryTakePages(pages))
            {
                grant.Release();
                return Status.QuotaExceeded;
            }

            var quota = self.Process.Quota;
            var charge = Charges.MemoryObject(pages);
            var charged = quota == null || quota.TryCharge(charge, 0);
            var memory = charged ? MemoryObject.TryCreateContiguous(self.Process.Id, self.Process.Space.HomeNode, pages, (flags & DmaFlags.Below4GiB) != 0) : null;
            if (memory == null)
            {
                if (charged)
                    quota?.Refund(charge, 0);
                if (grant != null)
                {
                    grant.ReturnPages(pages);
                    grant.Release();
                }

                return Status.QuotaExceeded;
            }

            if (quota != null)
                memory.AttachCharge(quota, charge, 0);
            if (grant != null)
            {
                // The memory is zeroed already, and from here on the device reaches it (#73).
                var isOpen = grant.TryOpen(memory.PhysicalBase, pages);
                if (isOpen)
                    memory.AttachGrant(grant);
                else
                    grant.ReturnPages(pages);
                grant.Release();
                if (!isOpen)
                {
                    memory.Release();
                    return Status.QuotaExceeded;
                }
            }

            info.Physical = memory.PhysicalBase.Value;
            // Through a grant, the memory is the grant's child, so revoking the device's grant takes it too (#57).
            status = grant != null
                ? CapabilityTree.GrantUnder(table, root, memory, MemoryRights, out info.Handle)
                : CapabilityTree.Grant(table, memory, MemoryRights, 0, out info.Handle);
            memory.Release();
            if (status == Status.Ok)
                status = self.Space.CopyOut((byte*)&info, infoAddress, DmaInfo.Size);
            return status;
        }

        /// <summary>DmaSync(memory, offset, length, direction): cache maintenance on DMA memory before or after a device uses it.</summary>
        public static Status DmaSync(KernelThread self, ulong handle, ulong offset, ulong length, ulong direction)
        {
            if (direction < DmaDirection.ToDevice || direction > (DmaDirection.ToDevice | DmaDirection.FromDevice))
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.MemoryObject, Rights.None, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var memory = (MemoryObject)target;
            var size = memory.Pages * UserRange.PageBytes;
            if (!memory.IsContiguous || offset > size || length > size - offset)
                status = Status.InvalidArgument;
            else
                HalCpu.SyncDma((ulong)PhysicalMemory.Map(memory.PhysicalBase) + offset, length, direction);
            target.Release();
            return status;
        }

        /// <summary>IoPortGrant(range): opens the range's ports to the calling process (x86).</summary>
        [KernelAllocates]
        public static Status IoPortGrant(KernelThread self, ulong handle)
        {
            if (!HalCpu.HasIoPorts)
                return Status.NotImplemented;
            var status = self.Process.Capabilities.Lookup(handle, ObjectType.IoPortRange, Rights.Read | Rights.Write, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var range = (IoPortRange)target;
            status = CapabilityTree.Locate(self.Process.Capabilities, handle, out var through);
            if (status == Status.Ok)
                status = range.Grant(self.Process, through);
            if (status == Status.Ok && !StillThere(self.Process.Capabilities, handle, through))
            {
                range.Withdraw(through);
                status = Status.InvalidHandle;
            }

            target.Release();
            return status;
        }

        /// <summary>
        /// The hardware root or a device's grant (#53), either with <see cref="Rights.Manage"/>: what DMA memory and MSIs are
        /// made through. <paramref name="grant"/> is the grant, holding a reference the caller gives back, or null for the root.
        /// </summary>
        private static Status LookupAllowance(CapabilityTable table, ulong handle, out DeviceGrant grant)
        {
            grant = null;
            var status = table.Lookup(handle, ObjectType.None, Rights.None, out var target, out var rights, out _);
            if (status != Status.Ok)
                return status;
            if (target.Type != ObjectType.HardwareRoot && target.Type != ObjectType.DeviceGrant)
                status = Status.WrongType;
            else if ((rights & Rights.Manage) == 0)
                status = Status.MissingRights;
            if (status != Status.Ok || target.Type == ObjectType.HardwareRoot)
            {
                target.Release();
                return status;
            }

            grant = (DeviceGrant)target;
            return Status.Ok;
        }

        private static bool StillThere(CapabilityTable table, ulong handle, Capability through) =>
            CapabilityTree.Locate(table, handle, out var now) == Status.Ok && now == through;

        /// <summary>MsiConfigure(root, deviceId, info): a new MSI; its IrqHandler and the address and data in <see cref="MsiInfo"/>.</summary>
        [KernelAllocates]
        public static Status MsiConfigure(KernelThread self, ulong root, ulong deviceId, ulong infoAddress)
        {
            if (deviceId > uint.MaxValue)
                return Status.InvalidArgument;
            var info = default(MsiInfo);
            var status = self.Space.CopyOut((byte*)&info, infoAddress, MsiInfo.Size);
            if (status != Status.Ok)
                return status;
            var table = self.Process.Capabilities;
            status = LookupAllowance(table, root, out var grant);
            if (status != Status.Ok)
                return status;

            // A grant's MSIs are its own device's, whatever the caller names.
            var handler = IrqHandler.TryCreateMsi(grant?.RequesterId ?? (uint)deviceId, grant, out var address, out var data, out var refused);
            var viaGrant = grant != null;
            grant?.Release();
            if (handler == null)
                return refused;
            info.Address = address;
            info.Data = data;
            // Through a grant, the MSI is the grant's child, so revoking the device's grant takes it too (#57).
            status = viaGrant
                ? CapabilityTree.GrantUnder(table, root, handler, CarvedRights | Rights.Bind, out info.Handle)
                : CapabilityTree.Grant(table, handler, CarvedRights | Rights.Bind, 0, out info.Handle);
            handler.Release();
            if (status == Status.Ok)
                status = self.Space.CopyOut((byte*)&info, infoAddress, MsiInfo.Size);
            return status;
        }
    }
}
