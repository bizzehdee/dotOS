#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Drivers.Block;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>One endpoint for the interfaces of all controllers (#82): the caller's badge says which it is.</summary>
    internal sealed class UsbServer : IUsbInterface
    {
        private readonly Gate _gate = new Gate();
        private readonly Dictionary<ulong, UsbSession> _sessions = new Dictionary<ulong, UsbSession>();
        private ulong _last;

        /// <summary>The badge for whoever may use it.</summary>
        public ulong Add(UsbSession session)
        {
            _gate.Enter();
            var badge = ++_last;
            _sessions[badge] = session;
            _gate.Exit();
            return badge;
        }

        public void Remove(ulong badge)
        {
            _gate.Enter();
            _sessions.Remove(badge);
            _gate.Exit();
        }

        public Status Open(Notification changed, ulong bits, out UsbSpeed speed, out uint depth, out uint descriptorBytes)
        {
            if (Find() is { } session)
                return session.Open(changed, bits, out speed, out depth, out descriptorBytes);
            speed = UsbSpeed.None;
            depth = descriptorBytes = 0;
            if (changed.IsValid)
                changed.Close();
            return Status.DeviceRemoved;
        }

        public Status ReadDescriptors(uint offset, out byte[] part)
        {
            part = new byte[0];
            return Find()?.ReadDescriptors(offset, out part) ?? Status.DeviceRemoved;
        }

        public Status Transfer(byte endpoint, uint bytes, MemoryObject buffer, out ulong transfer)
        {
            transfer = 0;
            return Find()?.Transfer(endpoint, bytes, buffer, out transfer) ?? Refuse(buffer);
        }

        public Status Request(ulong setup, MemoryObject buffer, out ulong transfer)
        {
            transfer = 0;
            return Find()?.Request(setup, buffer, out transfer) ?? Refuse(buffer);
        }

        public Status NextEnded(out ulong transfer, out Status result, out uint moved, out MemoryObject buffer)
        {
            transfer = 0;
            moved = 0;
            result = Status.Ok;
            buffer = default;
            return Find()?.NextEnded(out transfer, out result, out moved, out buffer) ?? Status.DeviceRemoved;
        }

        public Status GiveUp(byte endpoint) => Find()?.GiveUp(endpoint) ?? Status.DeviceRemoved;

        public Status ClearHalt(byte endpoint) => Find()?.ClearHalt(endpoint) ?? Status.DeviceRemoved;

        public Status SetHub(uint ports, uint thinkTime) => Find()?.SetHub(ports, thinkTime) ?? Status.DeviceRemoved;

        public Status ReserveAddress(uint port) => Find()?.ReserveAddress(port) ?? Status.DeviceRemoved;

        public Status AttachPort(uint port, UsbSpeed speed) => Find()?.AttachPort(port, speed) ?? Status.DeviceRemoved;

        public Status DetachPort(uint port) => Find()?.DetachPort(port) ?? Status.DeviceRemoved;

        public Status HubResult(out Status result)
        {
            result = Status.Ok;
            return Find()?.HubResult(out result) ?? Status.DeviceRemoved;
        }

        private static Status Refuse(MemoryObject buffer)
        {
            if (buffer.IsValid)
                buffer.Close();
            return Status.DeviceRemoved;
        }

        private UsbSession? Find()
        {
            _gate.Enter();
            _sessions.TryGetValue(IpcServer.CallerBadge, out var found);
            _gate.Exit();
            return found;
        }
    }
}
