using DotOS.Abi;
using DotKernel.Core.Caps;
using DotKernel.Core.Mm;

namespace DotKernel.Core.Threading
{
    /// <summary>
    /// What a debugger needs beyond ThreadSuspend, ThreadGetState and exception ports (#61): finding a process's threads,
    /// and reading and writing its memory (#193). All need <see cref="Rights.Manage"/> on the process, whose holder can already
    /// start threads in it.
    /// </summary>
    internal static unsafe class DebugCalls
    {
        private const int ChunkBytes = 512;         // a copy's stop on the 16 KiB kernel stack

        /// <summary>
        /// ProcessThread(process, after, info): the running thread with the lowest number above <paramref name="after"/>, as a
        /// <see cref="ProcessThreadInfo"/>; <see cref="Status.NotFound"/> when there is none. Going on from each number visits
        /// every thread that lives through the walk, whatever starts or ends meanwhile.
        /// </summary>
        [KernelAllocates]
        public static Status NextThread(KernelThread self, ulong processHandle, ulong after, ulong infoAddress)
        {
            var table = self.Process.Capabilities;
            var status = table.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var thread = ((Process)target).ReferenceThreadAfter(after);
            target.Release();
            if (thread == null)
                return Status.NotFound;

            ProcessThreadInfo info;
            info.Number = thread.ProcessNumber;
            status = CapabilityTree.Grant(table, thread, Rights.Manage, 0, out info.Handle);
            thread.Release();
            if (status != Status.Ok)
                return status;
            status = self.Space.CopyOut((byte*)&info, infoAddress, ProcessThreadInfo.Size);
            if (status != Status.Ok)
                CapabilityTree.Close(table, info.Handle);
            return status;
        }

        /// <summary>
        /// ProcessRead(process, address, buffer, length): copies at most <see cref="DebugLimits.MaxReadBytes"/> bytes from the
        /// process's memory to the caller's; <see cref="Status.InvalidAddress"/> when any of either is not mapped, after
        /// copying what came before it.
        /// </summary>
        public static Status Read(KernelThread self, ulong processHandle, ulong address, ulong buffer, ulong length)
        {
            if (length == 0 || length > DebugLimits.MaxReadBytes)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            var space = ((Process)target).Space;
            var chunk = stackalloc byte[ChunkBytes];
            for (ulong done = 0; done < length && status == Status.Ok; done += ChunkBytes)
            {
                // The sums may wrap; the copy checks each chunk's range against the user half.
                var bytes = length - done < ChunkBytes ? length - done : ChunkBytes;
                status = space.CopyIn(address + done, chunk, bytes);
                if (status == Status.Ok)
                    status = self.Space.CopyOut(chunk, buffer + done, bytes);
            }

            target.Release();
            return status;
        }

        /// <summary>
        /// ProcessWrite(process, address, buffer, length) (#193): copies at most <see cref="DebugLimits.MaxWriteBytes"/> bytes from
        /// the caller's memory to the process's, its code and constants included; <see cref="Status.InvalidAddress"/> when any of
        /// either is not mapped, after copying what came before it. New instructions are what every CPU runs once it returns.
        /// Never the caller itself: every program may manage itself, and one that was taken over could then change its own code,
        /// which W^X is there to prevent.
        /// </summary>
        public static Status Write(KernelThread self, ulong processHandle, ulong address, ulong buffer, ulong length)
        {
            if (length == 0 || length > DebugLimits.MaxWriteBytes)
                return Status.InvalidArgument;
            var status = self.Process.Capabilities.Lookup(processHandle, ObjectType.Process, Rights.Manage, out var target, out _, out _);
            if (status != Status.Ok)
                return status;
            if (target == self.Process)
            {
                target.Release();
                return Status.InvalidArgument;
            }

            var space = ((Process)target).Space;
            var chunk = stackalloc byte[ChunkBytes];
            var codeChanged = false;
            for (ulong done = 0; done < length && status == Status.Ok; done += ChunkBytes)
            {
                var bytes = length - done < ChunkBytes ? length - done : ChunkBytes;
                status = self.Space.CopyIn(buffer + done, chunk, bytes);
                if (status == Status.Ok)
                    status = space.Patch(chunk, address + done, bytes, ref codeChanged);
            }

            // Also after a failure: what came before it may be code.
            if (codeChanged)
                TlbShootdown.SynchroniseRunningInstructions();
            target.Release();
            return status;
        }
    }
}
