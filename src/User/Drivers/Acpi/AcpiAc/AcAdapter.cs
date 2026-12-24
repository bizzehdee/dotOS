#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>One AC adapter (#67).</summary>
    internal sealed class AcAdapter : WatchedDevice, IAcAdapter
    {
        private const ulong Period = 30 * Second;

        private readonly IAcpiDevice _firmware;
        private volatile bool _isKnown;
        private volatile bool _isOnline;

        public AcAdapter(ulong id, IAcpiDevice firmware)
            : base(id) => _firmware = firmware;

        public override IIpcDispatcher Dispatcher => new AcAdapterDispatcher(this);

        public override ulong Refresh()
        {
            var status = _firmware.Read(AcpiValue.AcOnline, 0, out var online);
            if (status != Status.Ok)
                return IsAway(status) ? Second : Period;
            var isOnline = online != 0;
            if (!_isKnown || isOnline != _isOnline)
                Debug.Print(isOnline ? "the adapter gives power" : "the adapter gives no power");
            _isOnline = isOnline;
            _isKnown = true;
            return Period;
        }

        public Status Read(out bool isOnline)
        {
            isOnline = _isOnline;
            return _isKnown ? Status.Ok : Status.WouldBlock;
        }
    }
}
