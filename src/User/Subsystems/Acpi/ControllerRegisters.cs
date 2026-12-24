#nullable enable
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.EmbeddedControl;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>The Embedded Controller's registers (#64), through the kernel's checked accesses.</summary>
    internal sealed class ControllerRegisters : IControllerRegisters
    {
        // Most answers come within this; a controller that takes longer is not worth keeping a CPU busy for.
        private const ulong BusyNanoseconds = 1_000_000;

        private readonly AcpiHost _host;
        private readonly ControllerLocation _location;

        public ControllerRegisters(AcpiHost host, ControllerLocation location)
        {
            _host = host;
            _location = location;
        }

        public ulong Nanoseconds => _host.Nanoseconds;

        public bool TryRead(bool status, out byte value)
        {
            ulong read = 0;
            var done = Access(status, write: false, ref read);
            value = (byte)read;
            return done;
        }

        public bool TryWrite(bool command, byte value)
        {
            ulong written = value;
            return Access(command, write: true, ref written);
        }

        public bool TryTakeLock() => !_location.NeedsLock || _host.TryTakeLock();

        public void GiveLock()
        {
            if (_location.NeedsLock)
                _host.GiveLock();
        }

        public void Pause(ulong waited)
        {
            if (waited >= BusyNanoseconds)
                Thread.Sleep(1);
        }

        private bool Access(bool isControl, bool write, ref ulong value) =>
            _host.Access(isControl ? _location.ControlSpace : _location.DataSpace, isControl ? _location.Control : _location.Data, 1, write, ref value)
            == AmlAccess.Done;
    }
}
