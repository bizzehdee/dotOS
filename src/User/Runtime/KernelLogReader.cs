using DotKernel.Abi;

namespace DotKernel.User.Runtime
{
    /// <summary>
    /// Reads the kernel's log ring (#60, <c>KernelLogRead</c>) from where the last read ended, with a copy of the hardware root
    /// that has the Read right: the Log subsystem's, which cannot carve with it. Bytes the ring dropped before they were
    /// read are skipped.
    /// </summary>
    public sealed unsafe class KernelLogReader
    {
        private readonly ulong _root;
        private long _next;

        public KernelLogReader(ulong root) => _root = root;

        /// <summary>Copies what the kernel wrote since the last read into <paramref name="buffer"/>; <paramref name="count"/> says how much.</summary>
        public Status Read(byte[] buffer, out int count)
        {
            count = 0;
            if (buffer == null || buffer.Length == 0)
                return Status.InvalidArgument;
            KernelLogInfo info;
            fixed (byte* bytes = buffer)
            {
                info.Buffer = (ulong)bytes;
                info.Length = (ulong)buffer.Length;
                info.Start = 0;
                info.Next = _next;
                var status = Syscalls.KernelLogRead(_root, &info);
                if (status != Status.Ok)
                    return status;
            }

            count = (int)(info.Next - info.Start);
            _next = info.Next;
            return Status.Ok;
        }
    }
}
