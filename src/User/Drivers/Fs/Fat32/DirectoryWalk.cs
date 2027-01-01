#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.Drivers.Fs.Fat32
{
    /// <summary>
    /// Goes through a directory's entries (#76), putting long names together: their parts come before the short entry, last part first, and
    /// belong to it only when all are there in order with its checksum. On the way it can look for room for a new entry.
    /// </summary>
    internal sealed class DirectoryWalk
    {
        /// <summary>A directory has no more places, whatever its chain says.</summary>
        public const uint MostSlots = 65536;

        /// <summary>How many places a disk writes at once, whatever happens.</summary>
        public const uint SlotsTogether = 512 / FatEntry.Bytes;

        private const int MostParts = 20;

        private readonly FatVolume _volume;
        private readonly FatNode _directory;
        private readonly char[] _long = new char[MostParts * FatEntry.PartLength];
        private readonly byte[] _raw = new byte[FatEntry.Bytes];
        private int _partsLeft;                             // before the short entry; -1 when there is no long name being read
        private int _longLength;
        private byte _checksum;
        private uint _firstPart;
        private uint _room;
        private uint _freeSlots;
        private ulong _at;
        private uint _leftHere;

        /// <param name="volume">Its volume.</param>
        /// <param name="directory">What to walk through.</param>
        /// <param name="from">The place to begin at: 0, or a <see cref="Slot"/> of an earlier walk.</param>
        public DirectoryWalk(FatVolume volume, FatNode directory, uint from = 0)
        {
            _volume = volume;
            _directory = directory;
            Slot = from;
            _partsLeft = -1;
        }

        /// <summary>The place that is looked at next.</summary>
        public uint Slot { get; private set; }

        /// <summary>The volume's label, once an entry with it was passed.</summary>
        public string? Label { get; private set; }

        /// <summary>
        /// How many free places in a row are wanted: in one sector if they fit there, so that no loss of power leaves a part of an entry.
        /// </summary>
        public uint Wanted { get; set; }

        /// <summary>The first of those places. At the end of the walk there always is one, though the directory may have to grow for it.</summary>
        public uint Room
        {
            get
            {
                if (HasRoom)
                    return _room;
                var first = Slot - _freeSlots;
                return IsApart(first) ? (first / SlotsTogether + 1) * SlotsTogether : first;
            }
        }

        /// <summary>Whether <see cref="Room"/> was found among entries, before the directory's end.</summary>
        public bool HasRoom => _freeSlots >= Wanted;

        /// <summary>The next file or directory; <see cref="Status.NotFound"/> past the last.</summary>
        public Status Next(out FatEntry? entry)
        {
            entry = null;
            for (; Slot < MostSlots; Slot++)
            {
                if (_leftHere == 0)
                {
                    var found = _volume.FindSlot(_directory, Slot, out _at, out _leftHere);
                    if (found != Status.Ok)
                        return found;
                }

                var status = _volume.Directories.Read(_at, _raw);
                if (status != Status.Ok)
                    return status;
                if (_raw[0] == 0)
                    return Status.NotFound;                 // nothing after it was ever used
                var at = _at;
                _at += FatEntry.Bytes;
                _leftHere--;
                if (_raw[0] == FatName.Free)
                {
                    _partsLeft = -1;
                    if (_freeSlots < Wanted)
                    {
                        if (_freeSlots == 0 || IsApart(_room))
                        {
                            _room = Slot;
                            _freeSlots = 0;
                        }

                        _freeSlots++;
                    }

                    continue;
                }

                if (_freeSlots < Wanted)
                    _freeSlots = 0;
                if ((_raw[11] & 0x3F) == FatEntry.LongName)
                {
                    TakePart();
                    continue;
                }

                var hasLong = _partsLeft == 0 && FatName.Checksum(_raw) == _checksum;
                _partsLeft = -1;
                if ((_raw[11] & FatEntry.Label) != 0)
                {
                    Label ??= FatName.FromShort(_raw, 0, isLabel: true);
                    continue;
                }

                if (_raw[0] == '.')
                    continue;                               // itself and the one above
                entry = new FatEntry { FirstSlot = hasLong ? _firstPart : Slot, Slot = Slot, At = at };
                _raw.AsSpan().CopyTo(entry.Raw);
                entry.ShortName = FatName.FromShort(_raw, _raw[FatEntry.SmallLettersAt]);
                entry.Name = hasLong ? LongName(entry.ShortName) : entry.ShortName;
                Slot++;
                return Status.Ok;
            }

            return Status.NotFound;
        }

        private bool IsApart(uint first) => Wanted <= SlotsTogether && first % SlotsTogether + Wanted > SlotsTogether;

        private void TakePart()
        {
            var number = FatEntry.NumberOf(_raw, out var isLast);
            if (isLast && number is > 0 and <= MostParts)
            {
                _firstPart = Slot;
                _checksum = _raw[13];
                _longLength = number * FatEntry.PartLength;
            }
            else if (_partsLeft <= 0 || number != _partsLeft || _raw[13] != _checksum)
            {
                _partsLeft = -1;
                return;
            }

            _partsLeft = number - 1;
            for (var i = 0; i < FatEntry.PartLength; i++)
                _long[_partsLeft * FatEntry.PartLength + i] = FatEntry.Character(_raw, i);
        }

        // What is wrong in it falls back to the short name.
        private string LongName(string shortName)
        {
            var length = 0;
            while (length < _longLength && _long[length] != 0)
                length++;
            var name = new string(new ReadOnlySpan<char>(_long).Slice(0, length));
            return FatName.IsAllowed(name) ? name : shortName;
        }
    }
}
