#nullable enable
using System.Threading;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>
    /// A ring that the driver fills and the controller empties (#81; §4.9.2, §4.9.3): one page, whose last entry leads back to the first. There is
    /// no more than one command or transfer in it at a time, so it is never full.
    /// </summary>
    internal sealed class ProducerRing
    {
        public const int Bytes = 4096;

        private const int Links = Bytes / Trb.Bytes - 1;        // the last entry's place
        private const uint ToggleCycle = 1 << 1;

        private readonly DmaBuffer _entries;
        private int _next;
        private uint _cycle;

        public ProducerRing(DmaBuffer entries)
        {
            _entries = entries;
            Reset();
        }

        public ulong Address => _entries.PhysicalAddress;

        /// <summary>Empty, with a cycle bit of 1. Only while the controller does not use it.</summary>
        public void Reset()
        {
            _entries.Span.Clear();
            _entries.SyncForDevice();
            _next = 0;
            _cycle = Trb.CycleBit;
        }

        /// <summary>Adds an entry and gives its address, which the controller names when it is done with it.</summary>
        public ulong Add(ulong parameter, uint status, uint control)
        {
            if (_next == Links)
            {
                Write(Links, Address, 0, Trb.ControlOf(TrbType.Link) | ToggleCycle);
                _next = 0;
                _cycle ^= Trb.CycleBit;
            }

            Write(_next, parameter, status, control);
            return Address + (ulong)(_next++ * Trb.Bytes);
        }

        // The controller may look at once: the cycle bit, which makes the entry its own, goes last.
        private void Write(int index, ulong parameter, uint status, uint control)
        {
            var at = index * Trb.Bytes;
            _entries.Write64(at, parameter);
            _entries.Write32(at + 8, status);
            _entries.SyncForDevice(at, Trb.Bytes);
            Interlocked.MemoryBarrier();
            _entries.Write32(at + 12, control | _cycle);
            _entries.SyncForDevice(at, Trb.Bytes);
        }
    }
}
