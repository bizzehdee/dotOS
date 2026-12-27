#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>One button, which only notifies, or one lid, which is also read (#67).</summary>
    internal sealed class Button : WatchedDevice, IButton
    {
        // ACPI 6.x, "Control Method Power Button": pressed, or for a lid changed. 2 is that it woke the machine.
        private const uint Pressed = 0x80;
        private const ulong Period = 60 * Second;

        private readonly ButtonKind _kind;
        private readonly IAcpiDevice? _lid;
        private volatile uint _presses;
        private volatile bool _isKnown;
        private volatile bool _isClosed;

        /// <param name="lid">What to read a lid with; null for a button.</param>
        public Button(ulong id, ButtonKind kind, IAcpiDevice? lid)
            : base(id)
        {
            _kind = kind;
            _lid = lid;
            _isKnown = lid == null;
        }

        public override IIpcDispatcher Dispatcher => new ButtonDispatcher(this);

        public override void Notified(uint value)
        {
            if (_lid != null || value != Pressed)
                return;
            _presses++;
            TellWatchers();
            Debug.Print(_kind == ButtonKind.Power ? "the power button was pressed" : "the sleep button was pressed");
        }

        public override ulong Refresh()
        {
            if (_lid == null)
                return Never;
            var status = _lid.Read(AcpiValue.LidOpen, 0, out var open);
            if (status != Status.Ok)
                return IsAway(status) ? Second : Period;
            var isClosed = open == 0;
            var isChanged = !_isKnown || isClosed != _isClosed;
            if (_isKnown && isClosed != _isClosed)
                _presses++;
            if (isChanged)
                Debug.Print(isClosed ? "the lid is closed" : "the lid is open");
            _isClosed = isClosed;
            _isKnown = true;
            if (isChanged)
                TellWatchers();
            return Period;
        }

        public Status Read(out ButtonKind kind, out uint presses, out bool isClosed)
        {
            kind = _kind;
            presses = _presses;
            isClosed = _isClosed;
            return _isKnown ? Status.Ok : Status.WouldBlock;
        }
    }
}
