using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Hardware
{
    /// <summary>
    /// A capability to the serial port the kernel logs to (#149): the Console subsystem types and prints on it. Bytes go
    /// through unchanged.
    /// </summary>
    public readonly struct SerialConsole
    {
        /// <summary>The most bytes one call to the kernel moves.</summary>
        private const int MaxTransfer = 512;

        public SerialConsole(ulong handle) => Handle = handle;

        public ulong Handle { get; }

        public bool IsValid => Handle != 0;

        /// <summary>Waits for typed bytes and copies them to <paramref name="buffer"/>; <paramref name="count"/> says how many.</summary>
        public unsafe Status Read(byte[] buffer, out int count)
        {
            count = 0;
            if (buffer == null || buffer.Length == 0)
                return Status.InvalidArgument;
            ulong read;
            Status status;
            fixed (byte* bytes = buffer)
                status = Syscalls.SerialRead(Handle, bytes, (ulong)(buffer.Length < MaxTransfer ? buffer.Length : MaxTransfer), 0, out read);
            if (status == Status.Ok)
                count = (int)read;
            return status;
        }

        /// <summary>Writes the first <paramref name="count"/> bytes of <paramref name="buffer"/>.</summary>
        public unsafe Status Write(byte[] buffer, int count)
        {
            if (buffer == null || count < 0 || count > buffer.Length)
                return Status.InvalidArgument;
            var status = Status.Ok;
            fixed (byte* bytes = buffer)
            {
                for (var at = 0; at < count && status == Status.Ok; at += MaxTransfer)
                    status = Syscalls.SerialWrite(Handle, bytes + at, (ulong)(count - at < MaxTransfer ? count - at : MaxTransfer));
            }

            return status;
        }
    }
}
