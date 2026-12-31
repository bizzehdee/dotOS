namespace DotKernel.Core.Mm
{
    /// <summary>
    /// Which memory is on which NUMA node (#103), as the firmware says, and how much of it is free. Nodes are numbered from 0 in
    /// the order they are added; <see cref="IndexOf"/> finds the number of a firmware's id. The firmware is not trusted: a range
    /// that is empty, wraps or overlaps an earlier one is refused, and what is beyond the limits is left out. A frame of no node
    /// is one that is given out last. Pure: compiled into the kernel and into tests/Host.
    /// </summary>
    internal unsafe struct MemoryNodes
    {
        public const int MaxNodes = 16;
        public const int MaxRanges = 64;

        /// <summary>No node: no preference, or the frame belongs to none.</summary>
        public const int None = -1;

        private const byte LocalDistance = 10;
        private const byte UsualDistance = 20;

        private fixed uint _ids[MaxNodes];
        private fixed ulong _free[MaxNodes];
        private fixed ulong _managed[MaxNodes];
        private fixed byte _distances[MaxNodes * MaxNodes];
        private fixed byte _order[MaxNodes * MaxNodes];
        private fixed ulong _first[MaxRanges];
        private fixed ulong _end[MaxRanges];
        private fixed ulong _hints[MaxRanges];
        private fixed int _nodes[MaxRanges];

        public int NodeCount { get; private set; }

        public int RangeCount { get; private set; }

        /// <summary>Ranges that were refused, and what the limits left out.</summary>
        public int Refused { get; private set; }

        public uint IdOf(int node) => _ids[node];

        public ulong FreeOn(int node) => _free[node];

        /// <summary>The frames of <paramref name="node"/> that the allocator hands out, free or not.</summary>
        public ulong ManagedOn(int node) => _managed[node];

        public int IndexOf(uint id)
        {
            for (var i = 0; i < NodeCount; i++)
            {
                if (_ids[i] == id)
                    return i;
            }

            return None;
        }

        /// <summary>The number of the node <paramref name="id"/>, which is added if it is new; <see cref="None"/> when there are too many.</summary>
        public int AddNode(uint id)
        {
            var known = IndexOf(id);
            if (known != None)
                return known;
            if (NodeCount == MaxNodes)
            {
                Refused++;
                return None;
            }

            _ids[NodeCount] = id;
            return NodeCount++;
        }

        /// <summary>The bytes from <paramref name="address"/> are on the node <paramref name="id"/>. Only whole frames count.</summary>
        public void AddMemory(ulong address, ulong bytes, uint id)
        {
            if (bytes == 0 || bytes > ~0UL - address)
            {
                Refused++;
                return;
            }

            var first = (address >> Hal.Contracts.PhysAddr.FrameShift) + (address % Hal.Contracts.PhysAddr.FrameSize == 0 ? 0UL : 1);
            var end = (address + bytes) >> Hal.Contracts.PhysAddr.FrameShift;
            var overlaps = false;
            for (var i = 0; i < RangeCount; i++)
                overlaps |= first < _end[i] && _first[i] < end;
            if (first >= end || overlaps || RangeCount == MaxRanges)
            {
                Refused++;
                return;
            }

            var node = AddNode(id);
            if (node == None)
                return;
            _first[RangeCount] = first;
            _end[RangeCount] = end;
            _nodes[RangeCount] = node;
            RangeCount++;
        }

        /// <summary>How far <paramref name="to"/> is from <paramref name="from"/>, 10 being a node's own memory. Less for another node makes no sense and is ignored.</summary>
        public void SetDistance(int from, int to, byte distance)
        {
            if (from != to && distance > LocalDistance)
                _distances[from * MaxNodes + to] = distance;
        }

        /// <summary>Once everything is added: for each node, every node from the nearest to the furthest, itself first.</summary>
        public void Finish()
        {
            for (var from = 0; from < NodeCount; from++)
            {
                for (var place = 0; place < NodeCount; place++)
                {
                    // Insertion, so that nodes that are equally far stay in the order of their numbers.
                    var at = place;
                    while (at > 0 && Distance(from, _order[from * MaxNodes + at - 1]) > Distance(from, place))
                    {
                        _order[from * MaxNodes + at] = _order[from * MaxNodes + at - 1];
                        at--;
                    }

                    _order[from * MaxNodes + at] = (byte)place;
                }
            }

            for (var i = 0; i < RangeCount; i++)
                _hints[i] = _first[i];
        }

        /// <summary>The node that is the <paramref name="place"/>-th nearest to <paramref name="node"/>, which is itself the 0th.</summary>
        public int Nearest(int node, int place) => _order[node * MaxNodes + place];

        public int NodeOfRange(int range) => _nodes[range];

        public ulong FirstOf(int range) => _first[range];

        public ulong EndOf(int range) => _end[range];

        /// <summary>No frame of the range before this one is free.</summary>
        public ulong HintOf(int range) => _hints[range];

        public void SetHint(int range, ulong frame) => _hints[range] = frame;

        public int NodeOf(ulong frame)
        {
            var range = RangeOf(frame);
            return range < 0 ? None : _nodes[range];
        }

        public void Took(int node, ulong frames)
        {
            if (node != None)
                _free[node] -= frames;
        }

        /// <summary><paramref name="frame"/> is free again.</summary>
        public void GotBack(ulong frame)
        {
            var range = RangeOf(frame);
            if (range < 0)
                return;
            _free[_nodes[range]]++;
            if (frame < _hints[range])
                _hints[range] = frame;
        }

        public void SetCounts(int node, ulong free, ulong managed)
        {
            _free[node] = free;
            _managed[node] = managed;
        }

        private readonly byte Distance(int from, int to)
        {
            var given = _distances[from * MaxNodes + to];
            return from == to ? LocalDistance : given != 0 ? given : UsualDistance;
        }

        private readonly int RangeOf(ulong frame)
        {
            for (var i = 0; i < RangeCount; i++)
            {
                if (frame >= _first[i] && frame < _end[i])
                    return i;
            }

            return -1;
        }
    }
}
