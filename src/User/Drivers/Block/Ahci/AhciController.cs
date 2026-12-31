#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.User.Runtime;

namespace DotOS.Drivers.Block.Ahci
{
    /// <summary>
    /// An AHCI controller (#70; ICH9 datasheet §14.4.1): takes it from the firmware, resets it, and brings every port up that has an
    /// ATA disk, then watches them all for disks that come and go (#72). Ports work side by side. No port multipliers, no native queueing.
    /// </summary>
    internal sealed class AhciController : IDiskController
    {
        /// <summary>The number, besides the ports', of the wait that ends when a disk comes or goes.</summary>
        public const int Watcher = MaxPorts;

        private const int MaxPorts = 32;
        private const int LookMilliseconds = 1_000;     // for an interrupt that was lost, or where there are none

        private const ulong CapabilitiesAt = 0x00;
        private const ulong ControlAt = 0x04;
        private const ulong InterruptsAt = 0x08;
        private const ulong PortsAt = 0x0C;
        private const ulong MoreCapabilitiesAt = 0x24;
        private const ulong HandoffAt = 0x28;

        private const uint Has64BitAddresses = 1u << 31;
        private const uint HasHandoff = 1 << 0;
        private const uint ResetBit = 1 << 0;
        private const uint InterruptsOn = 1 << 1;
        private const uint AhciOn = 1u << 31;
        private const uint FirmwareOwns = 1 << 0;
        private const uint SystemOwns = 1 << 1;
        private const uint FirmwareBusy = 1 << 4;

        private const int ResetMilliseconds = 1_000;
        private const int LinkMilliseconds = 1_000;
        private const int HandoffMilliseconds = 25;
        private const int HandoffBusyMilliseconds = 2_000;

        private readonly RegisterBlock _registers;
        private readonly Func<int, bool, DmaBuffer?> _allocate;
        private readonly Func<int, CompletionWait> _waitFor;
        private readonly Action<int> _wake;
        private readonly bool _interrupts;
        private readonly Action<bool>? _letUseMemory;
        private readonly Slot?[] _slots = new Slot?[MaxPorts];
        private readonly CompletionWait _watch;
        private readonly Gate _awake = new Gate();      // held while the machine sleeps, and by the watcher while it works
        private Lock _lock = new Lock();                // around the slots' states: disks are ejected on another thread
        private bool _isBelow4GiB;
        private readonly CompletionWait _start = new CompletionWait(null);
        private readonly CompletionWait?[] _waits = new CompletionWait?[MaxPorts];

        private AhciController(RegisterBlock registers, Func<int, bool, DmaBuffer?> allocate, Func<int, CompletionWait> waitFor, Action<int> wake, bool interrupts,
            Action<bool>? letUseMemory)
        {
            _letUseMemory = letUseMemory;
            _registers = registers;
            _allocate = allocate;
            _waitFor = waitFor;
            _wake = wake;
            _interrupts = interrupts;
            _watch = waitFor(Watcher);
        }

        private enum SlotState
        {
            Empty,

            /// <summary>Has a disk that is served.</summary>
            InUse,

            /// <summary>Its disk went, and may still be in use here.</summary>
            Gone,

            /// <summary>Has something that is not used until it was taken out: no disk for this driver, or an ejected one.</summary>
            Resting,

            /// <summary>Another thread is putting its disk to rest.</summary>
            Leaving,
        }

        /// <param name="registers">Its BAR 5.</param>
        /// <param name="allocate">DMA memory of so many bytes, below 4 GiB when true; null when there is none.</param>
        /// <param name="waitFor">What a request on a port waits on, or the <see cref="Watcher"/>; <paramref name="wake"/> ends it.</param>
        /// <param name="wake">Called with a port's number for each interrupt of it, and with <see cref="Watcher"/>.</param>
        /// <param name="interrupts">Whether the controller's interrupt reaches <see cref="OnInterrupt"/>.</param>
        /// <param name="letUseMemory">Called with false once it is the driver's, and with true once it is reset: until then it may still have the
        /// memory of a driver that was killed, which is somebody else's now (#169).</param>
        public static Status Open(RegisterBlock registers, Func<int, bool, DmaBuffer?> allocate, Func<int, CompletionWait> waitFor, Action<int> wake, bool interrupts,
            out AhciController? controller, Action<bool>? letUseMemory = null)
        {
            controller = null;
            if (registers.Length < AhciPort.FirstPortAt + AhciPort.PortBytes)
                return Status.InvalidArgument;
            if (registers.Read32(CapabilitiesAt) == uint.MaxValue)
                return Status.DeviceRemoved;
            controller = new AhciController(registers, allocate, waitFor, wake, interrupts, letUseMemory);
            return Status.Ok;
        }

        public Status FindDisks(List<IDisk> disks)
        {
            _awake.Enter();
            var status = Find(disks);
            _awake.Exit();
            return status;
        }

        private Status Find(List<IDisk> disks)
        {
            TakeFromFirmware();
            if (!Reset())
                return _start.IsCancelled ? Status.DeviceRemoved : Status.TimedOut;

            _isBelow4GiB = (_registers.Read32(CapabilitiesAt) & Has64BitAddresses) == 0;
            var implemented = _registers.Read32(PortsAt);
            for (var i = 0; i < MaxPorts; i++)
            {
                if ((implemented >> i & 1) == 0 || AhciPort.FirstPortAt + (ulong)(i + 1) * AhciPort.PortBytes > _registers.Length)
                    continue;
                var control = _allocate(AhciPort.ControlMemoryBytes, _isBelow4GiB);
                if (control == null)
                    return Status.QuotaExceeded;
                _waits[i] = _waitFor(i);
                var port = new AhciPort(i, _registers, control, _waits[i]!);
                port.BeginReset();
                _slots[i] = new Slot(port);
            }

            LetInterrupt();
            // Their links all come up in the same second, and their disks spin up side by side.
            _start.Poll(AllLinksUp, LinkMilliseconds);
            foreach (var slot in _slots)
            {
                if (_start.IsCancelled)
                    return Status.DeviceRemoved;
                if (slot != null)
                    Fill(slot, disks);
            }

            return Status.Ok;
        }

        public Status WaitForChanges(List<IDisk> gone, List<IDisk> found)
        {
            foreach (var slot in _slots)
            {
                if (slot is { State: SlotState.Gone })
                    slot.State = SlotState.Empty;       // the caller has let go of its disk
            }

            while (!_start.IsCancelled)
            {
                _awake.Enter();
                _lock.Enter();
                foreach (var slot in _slots)
                {
                    if (slot == null || slot.State is not (SlotState.InUse or SlotState.Resting) || !slot.Port.HasChanged)
                        continue;
                    if (slot.State == SlotState.InUse)
                        gone.Add(slot.Disk!);
                    slot.State = slot.State == SlotState.InUse ? SlotState.Gone : SlotState.Empty;
                    slot.Disk = null;
                }

                _lock.Exit();
                foreach (var slot in _slots)
                {
                    if (gone.Count != 0 || slot is not { State: SlotState.Empty } || !slot.Port.IsLinkUp)
                        continue;
                    slot.Port.BeginReset();
                    _start.Poll(() => slot.Port.IsLinkUp, LinkMilliseconds);
                    Fill(slot, found);
                }

                _awake.Exit();
                if (gone.Count + found.Count != 0)
                    return Status.Ok;
                if (!_watch.Idle(LookMilliseconds))
                    break;
            }

            return Status.DeviceRemoved;
        }

        public void Suspend()
        {
            _awake.Enter();
            foreach (var slot in _slots)
                slot?.Port.Suspend();
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) & ~InterruptsOn);
        }

        public void Resume()
        {
            TakeFromFirmware();
            if (!Reset())
                Debug.Print("the controller did not come back");
            foreach (var slot in _slots)
                slot?.Port.BeginReset();
            LetInterrupt();
            _start.Poll(AllLinksUp, LinkMilliseconds);
            foreach (var slot in _slots)
                slot?.Port.Resume();
            _awake.Exit();
        }

        private bool Reset()
        {
            _letUseMemory?.Invoke(false);
            // It must be in AHCI mode for the reset, which leaves it out of it (GHC.AE).
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | AhciOn);
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | ResetBit);
            if (!_start.Poll(() => (_registers.Read32(ControlAt) & ResetBit) == 0, ResetMilliseconds))
                return false;
            _letUseMemory?.Invoke(true);
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | AhciOn);
            return true;
        }

        private void LetInterrupt()
        {
            _registers.Write32(InterruptsAt, uint.MaxValue);
            if (_interrupts)
                _registers.Write32(ControlAt, _registers.Read32(ControlAt) | InterruptsOn);
        }

        /// <summary>Its port, when the platform says that disks can be taken off it.</summary>
        public int SlotOf(IDisk disk)
        {
            _lock.Enter();
            var number = Find(disk) is { } slot && slot.Port.IsForHotPlug ? slot.Port.Number : -1;
            _lock.Exit();
            return number;
        }

        public void PowerOff(IDisk disk)
        {
            _lock.Enter();
            var slot = Find(disk);
            if (slot != null)
                slot.State = SlotState.Leaving;
            _lock.Exit();
            if (slot == null)
                return;                 // it went already
            slot.Port.Rest();
            _lock.Enter();
            slot.Disk = null;
            slot.State = SlotState.Resting;
            _lock.Exit();
        }

        /// <summary>After each interrupt, on whichever thread waits for it: clears its causes and wakes the ports it was for.</summary>
        public void OnInterrupt()
        {
            var pending = _registers.Read32(InterruptsAt);
            if (pending == uint.MaxValue)
                return;                 // the controller is gone
            for (var i = 0; i < MaxPorts; i++)
            {
                if ((pending >> i & 1) == 0)
                    continue;
                var port = _slots[i]?.Port;
                port?.CollectEvents();
                _wake(i);
                if (port is { HasChanged: true })
                    _wake(Watcher);
            }

            // The ports' own causes first, or it is pending again at once.
            _registers.Write32(InterruptsAt, pending);
        }

        public void Cancel()
        {
            _start.Cancel();
            foreach (var wait in _waits)
                wait?.Cancel();
            _watch.Cancel();
            _wake(Watcher);
        }

        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) & ~InterruptsOn);
            var isStopped = true;
            foreach (var slot in _slots)
                isStopped &= slot == null || slot.Port.Stop();
            if (isStopped)
                return;
            // A port that will not let go of the memory: the whole controller then.
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | AhciOn);
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | ResetBit);
            CompletionWait.PollStopping(() => (_registers.Read32(ControlAt) & ResetBit) == 0, ResetMilliseconds);
        }

        private bool AllLinksUp()
        {
            foreach (var slot in _slots)
            {
                if (slot != null && !slot.Port.IsLinkUp)
                    return false;
            }

            return true;
        }

        // After its port's link was reset: finds out what is there, if anything.
        private void Fill(Slot slot, List<IDisk> disks)
        {
            var port = slot.Port;
            if (!port.IsLinkUp)
            {
                port.LeaveEmpty();
                return;
            }

            slot.Data ??= _allocate(AhciPort.DataMemoryBytes, _isBelow4GiB);
            AhciDisk? disk = null;
            var status = slot.Data == null ? Status.QuotaExceeded : port.Open(slot.Data, out disk);
            if (slot.Data == null)
                port.LeaveEmpty();
            if (status != Status.Ok)
                Debug.Print("port " + port.Number + " has no disk this drives: " + ((ulong)status).ToString());
            _lock.Enter();
            slot.Disk = disk;
            // One that went while it was looked at left an empty port, whose change this already forgot.
            slot.State = disk != null ? SlotState.InUse : port.IsLinkUp ? SlotState.Resting : SlotState.Empty;
            _lock.Exit();
            if (disk != null)
                disks.Add(disk);
        }

        // Under the lock.
        private Slot? Find(IDisk disk)
        {
            foreach (var slot in _slots)
            {
                if (slot is { State: SlotState.InUse } && slot.Disk == disk)
                    return slot;
            }

            return null;
        }

        // Firmware lets go at once, or says that it is still busy and gets longer.
        private void TakeFromFirmware()
        {
            if ((_registers.Read32(MoreCapabilitiesAt) & HasHandoff) == 0)
                return;
            _registers.Write32(HandoffAt, _registers.Read32(HandoffAt) | SystemOwns);
            if (_start.Poll(() => (_registers.Read32(HandoffAt) & FirmwareOwns) == 0, HandoffMilliseconds))
                return;
            if ((_registers.Read32(HandoffAt) & FirmwareBusy) != 0)
                _start.Poll(() => (_registers.Read32(HandoffAt) & FirmwareOwns) == 0, HandoffBusyMilliseconds);
        }

        private sealed class Slot
        {
            public Slot(AhciPort port) => Port = port;

            public AhciPort Port { get; }

            public DmaBuffer? Data { get; set; }

            public AhciDisk? Disk { get; set; }

            public SlotState State { get; set; }
        }
    }
}
