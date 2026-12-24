#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Block.Ahci
{
    /// <summary>
    /// An AHCI controller (#70; ICH9 datasheet §14.4.1): takes it from the firmware, resets it, and brings every port up that has an
    /// ATA disk. Ports work side by side. No port multipliers, no native queueing.
    /// </summary>
    internal sealed class AhciController : IDiskController
    {
        private const int MaxPorts = 32;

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
        private readonly AhciPort?[] _ports = new AhciPort?[MaxPorts];
        private readonly CompletionWait _start = new CompletionWait(null);
        private readonly CompletionWait?[] _waits = new CompletionWait?[MaxPorts];

        private AhciController(RegisterBlock registers, Func<int, bool, DmaBuffer?> allocate, Func<int, CompletionWait> waitFor, Action<int> wake, bool interrupts)
        {
            _registers = registers;
            _allocate = allocate;
            _waitFor = waitFor;
            _wake = wake;
            _interrupts = interrupts;
        }

        /// <param name="registers">Its BAR 5.</param>
        /// <param name="allocate">DMA memory of so many bytes, below 4 GiB when true; null when there is none.</param>
        /// <param name="waitFor">What a request on a port waits on; <paramref name="wake"/> ends it.</param>
        /// <param name="wake">Called with a port's number for each interrupt of it.</param>
        /// <param name="interrupts">Whether the controller's interrupt reaches <see cref="OnInterrupt"/>.</param>
        public static Status Open(RegisterBlock registers, Func<int, bool, DmaBuffer?> allocate, Func<int, CompletionWait> waitFor, Action<int> wake, bool interrupts,
            out AhciController? controller)
        {
            controller = null;
            if (registers.Length < AhciPort.FirstPortAt + AhciPort.PortBytes)
                return Status.InvalidArgument;
            if (registers.Read32(CapabilitiesAt) == uint.MaxValue)
                return Status.DeviceRemoved;
            controller = new AhciController(registers, allocate, waitFor, wake, interrupts);
            return Status.Ok;
        }

        public Status FindDisks(List<IDisk> disks)
        {
            TakeFromFirmware();
            // It must be in AHCI mode for the reset, which leaves it out of it (GHC.AE).
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | AhciOn);
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | ResetBit);
            if (!_start.Poll(() => (_registers.Read32(ControlAt) & ResetBit) == 0, ResetMilliseconds))
                return _start.IsCancelled ? Status.DeviceRemoved : Status.TimedOut;
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | AhciOn);

            var isBelow4GiB = (_registers.Read32(CapabilitiesAt) & Has64BitAddresses) == 0;
            var implemented = _registers.Read32(PortsAt);
            for (var i = 0; i < MaxPorts; i++)
            {
                if ((implemented >> i & 1) == 0 || AhciPort.FirstPortAt + (ulong)(i + 1) * AhciPort.PortBytes > _registers.Length)
                    continue;
                var control = _allocate(AhciPort.ControlMemoryBytes, isBelow4GiB);
                if (control == null)
                    return Status.QuotaExceeded;
                _waits[i] = _waitFor(i);
                _ports[i] = new AhciPort(i, _registers, control, _waits[i]!);
                _ports[i]!.BeginReset();
            }

            _registers.Write32(InterruptsAt, uint.MaxValue);
            if (_interrupts)
                _registers.Write32(ControlAt, _registers.Read32(ControlAt) | InterruptsOn);

            // Their links all come up in the same second, and their disks spin up side by side.
            _start.Poll(AllLinksUp, LinkMilliseconds);
            foreach (var port in _ports)
            {
                if (port == null || !port.IsLinkUp)
                    continue;
                if (_start.IsCancelled)
                    return Status.DeviceRemoved;
                var data = _allocate(AhciPort.DataMemoryBytes, isBelow4GiB);
                var status = data == null ? Status.QuotaExceeded : port.Open(data);
                if (status == Status.Ok)
                    disks.Add(port);
                else
                    Debug.Print("port " + port.Number + " has no disk this drives: " + ((ulong)status).ToString());
            }

            return Status.Ok;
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
                _ports[i]?.CollectEvents();
                _wake(i);
            }

            // The ports' own causes first, or it is pending again at once.
            _registers.Write32(InterruptsAt, pending);
        }

        public void Cancel()
        {
            _start.Cancel();
            foreach (var wait in _waits)
                wait?.Cancel();
        }

        public void Stop(bool surprise)
        {
            if (surprise)
                return;
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) & ~InterruptsOn);
            var isStopped = true;
            foreach (var port in _ports)
                isStopped &= port == null || port.Stop();
            if (isStopped)
                return;
            // A port that will not let go of the memory: the whole controller then.
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | AhciOn);
            _registers.Write32(ControlAt, _registers.Read32(ControlAt) | ResetBit);
            CompletionWait.PollStopping(() => (_registers.Read32(ControlAt) & ResetBit) == 0, ResetMilliseconds);
        }

        private bool AllLinksUp()
        {
            foreach (var port in _ports)
            {
                if (port != null && !port.IsLinkUp)
                    return false;
            }

            return true;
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
    }
}
