using DotKernel.Abi;
using DotKernel.Core.Threading;

namespace DotKernel.Core.Debug
{
    /// <summary>
    /// KernelLogRead(root, info) (#60): copies the kernel log ring to the caller, from <see cref="KernelLogInfo.Start"/>'s
    /// input position (passed in <c>Next</c>). It needs the hardware root with <see cref="Rights.Read"/>: kernel lines carry
    /// kernel addresses, so only a holder Init chose (the Log subsystem, with a read-only copy that cannot carve) may read them.
    /// </summary>
    internal static unsafe class KernelLogCalls
    {
        private const ulong MaxLength = 64 * 1024;

        public static Status Read(KernelThread self, ulong rootHandle, ulong infoAddress)
        {
            var info = default(KernelLogInfo);
            var status = self.Space.CopyIn(infoAddress, (byte*)&info, KernelLogInfo.Size);
            if (status != Status.Ok)
                return status;
            if (info.Length == 0 || info.Length > MaxLength)
                return Status.InvalidArgument;
            status = self.Process.Capabilities.Lookup(rootHandle, ObjectType.HardwareRoot, Rights.Read, out var root, out _, out _);
            if (status != Status.Ok)
                return status;
            root.Release();

            // Into a kernel buffer first, then out: the copy-out may fault, and the ring must not be read twice.
            var buffer = stackalloc byte[4096];
            var from = info.Next;
            var end = from;
            var copied = 0UL;
            long start = -1;
            while (copied < info.Length)
            {
                var chunk = info.Length - copied < 4096 ? (int)(info.Length - copied) : 4096;
                end = LogRing.Copy(from, buffer, chunk, out var chunkStart);
                if (start < 0)
                    start = chunkStart;
                var count = (ulong)(end - chunkStart);
                if (count == 0)
                    break;
                status = self.Space.CopyOut(buffer, info.Buffer + copied, count);
                if (status != Status.Ok)
                    return status;
                copied += count;
                from = end;
            }

            info.Start = start < 0 ? info.Next : start;
            info.Next = end;
            return self.Space.CopyOut((byte*)&info, infoAddress, KernelLogInfo.Size);
        }
    }
}
