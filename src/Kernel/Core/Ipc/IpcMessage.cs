using System.Runtime.InteropServices;

namespace DotKernel.Core.Ipc
{
    /// <summary>A message's register part (#35): info, badge and the 4 register words, as it travels between threads.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct IpcMessage
    {
        public ulong Info;
        public ulong Badge;
        public fixed ulong Words[4];
    }

    /// <summary>What a thread is blocked on in IPC (#35).</summary>
    internal enum IpcWait
    {
        None = 0,

        /// <summary>Queued on an endpoint with a message to send (a Send or the first half of a Call).</summary>
        Sending,

        /// <summary>Queued on an endpoint for a message.</summary>
        Receiving,

        /// <summary>Its Call was delivered; waiting for the receiver's Reply.</summary>
        AwaitingReply,

        /// <summary>It received a Call whose caller had not yet switched out; waiting for the caller's scheduling entity (#39).</summary>
        AwaitingLoan,
    }
}
