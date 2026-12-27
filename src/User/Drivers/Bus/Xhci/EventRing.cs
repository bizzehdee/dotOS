#nullable enable
using System.Threading;

namespace DotKernel.Drivers.Usb.Xhci
{
    /// <summary>The ring in which the controller says what happened (#81; §4.9.4), in one segment.</summary>
    internal sealed class EventRing
    {
        public const int Bytes = 4096;
        public const int Entries = Bytes / Trb.Bytes;

        /// <summary>Of the table that names the segments (§6.5), with one entry.</summary>
        public const int TableBytes = 16;

        private readonly DmaBuffer _entries;
        private readonly DmaBuffer _table;
        private int _next;
        private uint _cycle;

        public EventRing(DmaBuffer entries, DmaBuffer table)
        {
            _entries = entries;
            _table = table;
            Reset();
        }

        public ulong TableAddress => _table.PhysicalAddress;

        /// <summary>The entry that is looked at next.</summary>
        public ulong Next => _entries.PhysicalAddress + (ulong)(_next * Trb.Bytes);

        /// <summary>Empty. Only while the controller does not use it.</summary>
        public void Reset()
        {
            _entries.Span.Clear();
            _entries.SyncForDevice();
            _table.Write64(0, _entries.PhysicalAddress);
            _table.Write64(8, Entries);
            _table.SyncForDevice();
            _next = 0;
            _cycle = Trb.CycleBit;
        }

        public bool TryTake(out Trb found)
        {
            found = default;
            var at = _next * Trb.Bytes;
            _entries.SyncForCpu(at, Trb.Bytes);
            var control = _entries.Read32(at + 12);
            if ((control & Trb.CycleBit) != _cycle)
                return false;
            Interlocked.MemoryBarrier();                // the cycle bit before the rest
            found = new Trb(_entries.Read32(at) | (ulong)_entries.Read32(at + 4) << 32, _entries.Read32(at + 8), control);
            _next++;
            if (_next == Entries)
            {
                _next = 0;
                _cycle ^= Trb.CycleBit;
            }

            return true;
        }
    }
}
