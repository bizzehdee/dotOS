#nullable enable
using System.Threading;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>
    /// A ring that the driver fills and the controller empties (#81; §4.9.2, §4.9.3): one page. What belongs together lies together
    /// (<see cref="Begin"/>), so the entry that leads back to the start is wherever the next would not fit any more. The controller is never
    /// more than <see cref="MostWaiting"/> entries behind, so the ring is never full.
    /// </summary>
    internal sealed class ProducerRing
    {
        public const int Bytes = 4096;

        /// <summary>The most entries that begin together.</summary>
        public const int MostTogether = 18;

        /// <summary>Leaves room for what is skipped at the end, and for the entry that leads back.</summary>
        public const int MostWaiting = Bytes / Trb.Bytes - MostTogether - 1;

        private const int Links = Bytes / Trb.Bytes - 1;        // the last place that can lead back
        private const uint ToggleCycle = 1 << 1;

        private readonly DmaBuffer _entries;
        private int _next;
        private int _first;
        private uint _firstControl;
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
            var at = Begin(1);
            Put(parameter, status, control);
            End();
            return at;
        }

        /// <summary>For so many entries, each with <see cref="Put"/>: the address of the first. None is the controller's before <see cref="End"/>.</summary>
        public ulong Begin(int count)
        {
            if (_next + count > Links)
            {
                // What is skipped has to look used, or it would pass for new the time after next.
                for (var i = _next + 1; i <= Links; i++)
                    Write(i, 0, 0, _cycle);
                Write(_next, Address, 0, Trb.ControlOf(TrbType.Link) | ToggleCycle | _cycle);
                _next = 0;
                _cycle ^= Trb.CycleBit;
            }

            _first = _next;
            return Address + (ulong)(_next * Trb.Bytes);
        }

        public void Put(ulong parameter, uint status, uint control)
        {
            // The controller stops at the first, which is made its own last.
            if (_next == _first)
                _firstControl = control | _cycle;
            Write(_next, parameter, status, control | (_next == _first ? _cycle ^ Trb.CycleBit : _cycle));
            _next++;
        }

        public void End()
        {
            Interlocked.MemoryBarrier();
            _entries.Write32(_first * Trb.Bytes + 12, _firstControl);
            _entries.SyncForDevice(_first * Trb.Bytes, Trb.Bytes);
        }

        // The controller may look at once: the cycle bit goes last.
        private void Write(int index, ulong parameter, uint status, uint control)
        {
            var at = index * Trb.Bytes;
            _entries.Write64(at, parameter);
            _entries.Write32(at + 8, status);
            _entries.SyncForDevice(at, Trb.Bytes);
            Interlocked.MemoryBarrier();
            _entries.Write32(at + 12, control);
            _entries.SyncForDevice(at, Trb.Bytes);
        }
    }
}
