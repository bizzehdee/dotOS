#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>
    /// A device whose state the firmware's code gives (#67). <see cref="Refresh"/> asks the firmware, on the driver's own thread, and
    /// keeps one unchanging reading, which clients get at once: none of them waits for the firmware. Tested on the host.
    /// </summary>
    internal abstract class WatchedDevice
    {
        private const int MaxWatchers = 4;
        private const ulong ChangedBit = 1;

        private readonly List<Watcher> _watchers = new List<Watcher>();
        private Lock _lock = new Lock();

        protected const ulong Second = 1_000_000_000;

        /// <summary>Nothing to look at until the firmware notifies.</summary>
        public const ulong Never = ulong.MaxValue;

        protected WatchedDevice(ulong id) => Id = id;

        public ulong Id { get; }

        /// <summary>What serves the device's interface.</summary>
        public abstract IIpcDispatcher Dispatcher { get; }

        /// <summary>Reads the device; in how many nanoseconds to do it again.</summary>
        public abstract ulong Refresh();

        /// <summary>The firmware notified <paramref name="value"/>; a <see cref="Refresh"/> follows.</summary>
        public virtual void Notified(uint value)
        {
        }

        /// <summary>For the device's interface (#79): who wants to hear when its reading changes. A client that ended is not noticed, so the oldest makes room.</summary>
        public Status Watch(Notification changed)
        {
            var badge = IpcServer.CallerBadge;
            _lock.Enter();
            var index = _watchers.FindIndex(watcher => watcher.Badge == badge);
            if (index < 0 && _watchers.Count == MaxWatchers)
                index = 0;
            if (index >= 0)
            {
                _watchers[index].Changed.Close();
                _watchers.RemoveAt(index);
            }

            _watchers.Add(new Watcher(badge, changed));
            _lock.Exit();
            return Status.Ok;
        }

        /// <summary>To be called when the reading has changed.</summary>
        protected void TellWatchers()
        {
            _lock.Enter();
            foreach (var watcher in _watchers)
                watcher.Changed.Signal(ChangedBit);
            _lock.Exit();
        }

        /// <summary>The ACPI subsystem starts, or was restarted during the call: what was read last still counts, and it is asked again soon.</summary>
        protected static bool IsAway(Status status) => status is Status.WouldBlock or Status.PeerDied;

        protected static ulong ReadOr(IAcpiDevice firmware, AcpiValue what, byte index, ulong otherwise, ref bool isAway)
        {
            var status = firmware.Read(what, index, out var value);
            isAway |= IsAway(status);
            return status == Status.Ok ? value : otherwise;
        }

        private sealed class Watcher
        {
            public Watcher(ulong badge, Notification changed)
            {
                Badge = badge;
                Changed = changed;
            }

            public ulong Badge { get; }

            public Notification Changed { get; }
        }
    }
}
