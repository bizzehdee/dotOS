#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Drivers.Usb;
using DotOS.Ipc;

namespace DotOS.Drivers.Block.UsbStorage
{
    /// <summary>
    /// A USB device with disks (#84): a stick with one, or a card reader with some, whose media come and go. All share its two endpoints, and
    /// so one gate and one piece of memory.
    /// </summary>
    internal sealed class UsbDiskController : IDiskController
    {
        /// <summary>The most in one request: what the bus moves at once.</summary>
        public const int DataBytes = 64 * 1024;

        private const ulong LookNanoseconds = 1_000_000_000;
        private const ulong WakeBit = 1;

        private readonly UsbLink _link;
        private readonly BulkTransport _transport;
        private readonly Action<string> _log;
        private readonly int _milliseconds;
        private readonly Notification _wake;
        private readonly byte[] _data = new byte[DataBytes];
        private readonly List<ScsiUnit> _units = new List<ScsiUnit>();
        private volatile bool _isCancelled;
        private bool _hasSlept;                         // under the gate

        private UsbDiskController(UsbLink link, BulkTransport transport, Action<string> log, int milliseconds, Notification wake)
        {
            _link = link;
            _transport = transport;
            _log = log;
            _milliseconds = milliseconds;
            _wake = wake;
        }

        public Gate Gate { get; } = new Gate();

        public Span<byte> Data => _data;

        /// <param name="milliseconds">How long a request may take.</param>
        public static Status Open(UsbLink link, Action<string> log, int milliseconds, out UsbDiskController? controller)
        {
            controller = null;
            var transport = BulkTransport.Open(link);
            if (transport == null)
                return Status.NotFound;
            var wake = Notification.Create(out var status);
            if (status == Status.Ok)
                controller = new UsbDiskController(link, transport, log, milliseconds, wake);
            return status;
        }

        public Status FindDisks(List<IDisk> disks)
        {
            Gate.Enter();
            var last = _transport.FindLastUnit();
            Gate.Exit();
            for (var i = 0; i <= last && !IsOver; i++)
            {
                Gate.Enter();
                var unit = new ScsiUnit(_transport, _link, (byte)i, _milliseconds);
                var status = unit.Identify(out var isDisk, out var name);
                if (status == Status.Ok && isDisk)
                {
                    _log("unit " + i + ": " + name + (unit.IsRemovable ? ", removable" : string.Empty));
                    _units.Add(unit);
                    TryOpen(unit, unit.WaitUntilReady(), disks);
                }
                else if (!IsOver)
                {
                    _log("unit " + i + (status == Status.Ok ? " is no disk" : " does not say what it is: " + ((ulong)status).ToString()));
                }

                Gate.Exit();
            }

            return Status.Ok;
        }

        public Status WaitForChanges(List<IDisk> gone, List<IDisk> found)
        {
            while (true)
            {
                var hasRemovable = false;
                Gate.Enter();
                ReturnFromSleep();
                Gate.Exit();
                foreach (var unit in _units)
                {
                    hasRemovable |= unit.IsRemovable;
                    // A fixed one is only another after a sleep.
                    if ((!unit.IsRemovable && (unit.Disk is { IsGone: false } || unit.LeftAlone == unit.Medium)) || IsOver)
                        continue;
                    Gate.Enter();
                    Look(unit, gone, found);
                    Gate.Exit();
                }

                if (IsOver)
                    return Status.DeviceRemoved;
                if (gone.Count + found.Count != 0)
                    return Status.Ok;
                _wake.Wait(hasRemovable ? LookNanoseconds : 0, out _);
            }
        }

        public int SlotOf(IDisk disk) => ((UsbDisk)disk).Unit.Number;

        public void PowerOff(IDisk disk)
        {
            var drive = (UsbDisk)disk;
            Gate.Enter();
            if (drive.Unit.Disk == drive)
            {
                drive.Unit.Disk = null;
                drive.Unit.LeftAlone = drive.Unit.Medium;
                drive.Unit.StopMedium();
            }

            Gate.Exit();
        }

        public void Suspend()
        {
            Gate.Enter();
            foreach (var unit in _units)
            {
                if (!IsOver)
                    unit.Remember();
            }
        }

        // The bus may still be looking for the device, which Device does not wait for: whoever has the gate next does.
        public void Resume()
        {
            _hasSlept = true;
            Gate.Exit();
            _wake.Signal(WakeBit);
        }

        /// <summary>Under <see cref="Gate"/>: finds out what became of the media while the machine slept, once.</summary>
        public void ReturnFromSleep()
        {
            if (!_hasSlept)
                return;
            _hasSlept = false;
            foreach (var unit in _units)
            {
                if (!IsOver)
                    unit.Return();
            }
        }

        public void Cancel()
        {
            _isCancelled = true;
            _link.Cancel();
            _wake.Signal(WakeBit);
        }

        public void Stop(bool surprise)
        {
            _link.Close();
            _wake.Close();
        }

        public void Nudge() => _link.Nudge();

        public void Log(string line) => _log(line);

        private bool IsOver => _isCancelled || _link.IsOver;

        // One that went is said to be gone first; what took its place is looked at when nobody uses it any more.
        private void Look(ScsiUnit unit, List<IDisk> gone, List<IDisk> found)
        {
            var isReady = unit.IsReady();
            if (unit.Disk is UsbDisk disk)
            {
                if (!disk.IsGone || IsOver)
                    return;
                gone.Add(disk);
                unit.Disk = null;
            }
            else if (isReady && unit.LeftAlone != unit.Medium)
            {
                TryOpen(unit, Status.Ok, found);
            }
        }

        private void TryOpen(ScsiUnit unit, Status status, List<IDisk> found)
        {
            // Before anything is asked of it: when it is changed meanwhile, what was found is not of the one that is there.
            var medium = unit.Medium;
            ulong blocks = 0;
            uint blockBytes = 0;
            if (status == Status.Ok)
                status = unit.Measure(out blocks, out blockBytes);
            var isReadOnly = status == Status.Ok && unit.IsWriteProtected();
            if (IsOver || unit.Medium != medium)
                return;
            if (status == Status.Ok && DiskLimits.IsBlockSize(blockBytes))
            {
                unit.Disk = new UsbDisk(this, unit, blocks, blockBytes, isReadOnly);
                found.Add(unit.Disk);
                return;
            }

            if (status == Status.NotFound)
                return;
            unit.LeftAlone = medium;
            _log("unit " + unit.Number + (status == Status.Ok ? " has blocks of " + blockBytes + " bytes, which this does not drive" : " cannot be used: " + ((ulong)status).ToString()));
        }
    }
}
