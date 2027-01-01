using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.ProcessSubsystem
{
    // What the running programs use of their quotas (#215).
    internal sealed partial class ProcessService
    {
        public Status Running(uint index, out ulong process, out string name)
        {
            process = 0;
            name = string.Empty;
            if (IpcServer.CallerBadge != IProcessService.ViewerBadge)
                return Status.MissingRights;
            s_lock.Enter();
            for (var i = 0; i < MaxEntries && process == 0; i++)
            {
                var entry = _entries[i];
                if (entry?.Child == null || entry.Done || index-- != 0)
                    continue;
                process = entry.Id;
                name = entry.Name;
            }

            s_lock.Exit();
            return process == 0 ? Status.NotFound : Status.Ok;
        }

        public Status Use(ulong process, QuotaPart part, out ulong limit, out ulong used, out ulong peak)
        {
            limit = used = peak = 0;
            if (IpcServer.CallerBadge != IProcessService.ViewerBadge)
                return Status.MissingRights;
            QuotaInfo quota = default;
            Status status;
            if (process == IProcessService.Pool)
            {
                status = CurrentProcess.Quota(out quota);
            }
            else
            {
                status = Status.NotFound;
                s_lock.Enter();
                for (var i = 0; i < MaxEntries; i++)
                {
                    var entry = _entries[i];
                    if (entry?.Child != null && !entry.Done && entry.Id == process)
                        status = entry.Child.Quota(out quota);
                }

                s_lock.Exit();
            }

            if (status != Status.Ok)
                return status;
            switch (part)
            {
                case QuotaPart.Memory when process == IProcessService.Pool:
                    // What another app could take: not what is left of Process's own guarantee, nor the headroom.
                    used = quota.MemoryUsed;
                    peak = quota.MemoryPeak;
                    var kept = IProcessService.Headroom + (quota.MemoryGuaranteed > used ? quota.MemoryGuaranteed - used : 0);
                    limit = used + (quota.MemoryAvailable > kept ? quota.MemoryAvailable - kept : 0);
                    return Status.Ok;
                case QuotaPart.GuaranteedMemory:
                    limit = quota.MemoryGuaranteed;
                    used = peak = quota.MemoryUsed < limit ? quota.MemoryUsed : limit;
                    return Status.Ok;
                case QuotaPart.Memory:
                    limit = quota.MemoryLimit;
                    used = quota.MemoryUsed;
                    peak = quota.MemoryPeak;
                    return Status.Ok;
                case QuotaPart.Threads:
                    limit = quota.ThreadLimit;
                    used = quota.ThreadsUsed;
                    peak = quota.ThreadsPeak;
                    return Status.Ok;
                case QuotaPart.Capabilities:
                    limit = quota.CapabilityLimit;
                    used = quota.CapabilitiesUsed;
                    peak = quota.CapabilitiesPeak;
                    return Status.Ok;
                case QuotaPart.CpuWeight:
                    limit = used = peak = quota.CpuWeight;
                    return Status.Ok;
                default:
                    return Status.InvalidArgument;
            }
        }
    }
}
