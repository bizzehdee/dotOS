#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.Drivers.Block.UsbStorage
{
    /// <summary>A medium in a unit (#84). Once another may be there, this one is gone for good.</summary>
    internal sealed class UsbDisk : IDisk
    {
        private readonly UsbDiskController _controller;
        private readonly int _medium;
        private readonly Func<bool> _hasEnded;
        private volatile bool _isCancelled;

        public UsbDisk(UsbDiskController controller, ScsiUnit unit, ulong blocks, uint blockBytes, bool isReadOnly)
        {
            _controller = controller;
            _medium = unit.Medium;
            _hasEnded = () => _isCancelled;
            Unit = unit;
            Blocks = blocks;
            BlockBytes = blockBytes;
            IsReadOnly = isReadOnly;
        }

        public ScsiUnit Unit { get; }

        public ulong Blocks { get; }

        public uint BlockBytes { get; }

        public uint MaxBlocks => UsbDiskController.DataBytes / BlockBytes;

        public bool IsReadOnly { get; }

        public Span<byte> Data => _controller.Data;

        public Gate Gate => _controller.Gate;

        public bool IsGone => _isCancelled || Unit.Medium != _medium;

        public Status Read(ulong block, uint count) => HasGone() ? Status.DeviceRemoved : End(Unit.Read(block, count, Data.Slice(0, (int)(count * BlockBytes)), _hasEnded));

        public Status Write(ulong block, uint count) => HasGone() ? Status.DeviceRemoved : End(Unit.Write(block, count, Data.Slice(0, (int)(count * BlockBytes)), _hasEnded));

        public Status Flush()
        {
            if (HasGone())
                return Status.DeviceRemoved;
            var status = Unit.Flush(_hasEnded, out var isUnknown);
            if (isUnknown)
                _controller.Log("unit " + Unit.Number + " cannot be told to write its cache");
            return End(status);
        }

        public void Cancel()
        {
            _isCancelled = true;
            _controller.Nudge();
        }

        // Under the gate, before anything is asked of it: the machine may have slept.
        private bool HasGone()
        {
            _controller.ReturnFromSleep();
            return IsGone;
        }

        private Status End(Status status) => IsGone ? Status.DeviceRemoved : status;
    }
}
