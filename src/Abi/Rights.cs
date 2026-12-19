using System;

namespace DotKernel.Abi
{
    /// <summary>
    /// What a capability allows (#33, plan P1). A derived capability can only have fewer rights than its parent. Shared by
    /// the kernel and user images; bit values are permanent: append only. Public since #48, so safe code can say which
    /// rights a capability it passes on keeps.
    /// </summary>
    [Flags]
    public enum Rights : ulong
    {
        None = 0,

        /// <summary>Make another capability to the same object (CapDuplicate).</summary>
        Duplicate = 1 << 0,

        /// <summary>Send it to another process in an IPC message.</summary>
        Transfer = 1 << 1,

        /// <summary>Revoke every capability derived from it (CapRevoke).</summary>
        Revoke = 1 << 2,

        /// <summary>Memory: map readable, writable, executable.</summary>
        Read = 1 << 3,
        Write = 1 << 4,
        Execute = 1 << 5,

        /// <summary>Endpoints: send and call, receive and reply.</summary>
        Send = 1 << 6,
        Receive = 1 << 7,

        /// <summary>Notifications.</summary>
        Signal = 1 << 8,
        Wait = 1 << 9,

        /// <summary>Threads, processes, address spaces: control them (create threads in, suspend, read and set state, kill).</summary>
        Manage = 1 << 10,

        /// <summary>IRQ handlers: bind to a notification and acknowledge.</summary>
        Bind = 1 << 11,

        All = Duplicate | Transfer | Revoke | Read | Write | Execute | Send | Receive | Signal | Wait | Manage | Bind,
    }
}
