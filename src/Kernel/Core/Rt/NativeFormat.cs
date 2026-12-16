namespace DotKernel.Core.Rt
{
    // Reads ILC's NativeFormat blobs (dotnet/runtime v11.0.1, Common/Internal/NativeFormat/
    // NativeFormatReader.cs and NativeFormatReader.Primitives.cs): variable-length unsigned integers
    // and the sparse NativeArray. Every read is checked against the blob's size, so corrupt data gives
    // false instead of a read outside the blob. Pure: compiled into the kernel and into tests/Host.
    internal readonly unsafe struct NativeFormat
    {
        private const uint ArrayBlockSize = 16;

        private readonly byte* _base;
        private readonly uint _size;

        public NativeFormat(byte* data, uint size)
        {
            _base = data;
            _size = size;
        }

        // An unsigned integer of 1 to 5 bytes: the low bits of the first byte say how many follow.
        public bool TryDecodeUnsigned(uint offset, out uint value, out uint next)
        {
            value = 0;
            next = 0;
            if (offset >= _size)
                return false;

            var p = _base + offset;
            uint first = p[0];
            uint length;
            if ((first & 1) == 0)
            {
                length = 1;
                value = first >> 1;
            }
            else if ((first & 2) == 0)
            {
                length = 2;
                if (!Fits(offset, length))
                    return false;
                value = (first >> 2) | ((uint)p[1] << 6);
            }
            else if ((first & 4) == 0)
            {
                length = 3;
                if (!Fits(offset, length))
                    return false;
                value = (first >> 3) | ((uint)p[1] << 5) | ((uint)p[2] << 13);
            }
            else if ((first & 8) == 0)
            {
                length = 4;
                if (!Fits(offset, length))
                    return false;
                value = (first >> 4) | ((uint)p[1] << 4) | ((uint)p[2] << 12) | ((uint)p[3] << 20);
            }
            else if ((first & 16) == 0)
            {
                length = 5;
                if (!Fits(offset, length))
                    return false;
                value = ReadU32(p + 1);
            }
            else
            {
                return false;
            }

            next = offset + length;
            return true;
        }

        // NativeArray.TryGetAt: the array header is an unsigned (count << 2 | index entry size), followed by
        // one block offset per 16 elements, each leading to a small binary tree of up to 16 elements.
        // False when the element is absent or the data is corrupt.
        public bool TryGetArrayElement(uint arrayOffset, uint index, out uint elementOffset)
        {
            elementOffset = 0;
            if (!TryDecodeUnsigned(arrayOffset, out var header, out var baseOffset))
                return false;

            var count = header >> 2;
            var entrySize = header & 3;
            if (entrySize > 2 || index >= count)
                return false;

            var block = index / ArrayBlockSize;
            uint offset;
            if (entrySize == 0)
            {
                if (!Fits(baseOffset + block, 1))
                    return false;
                offset = _base[baseOffset + block];
            }
            else if (entrySize == 1)
            {
                if (!Fits(baseOffset + 2 * block, 2))
                    return false;
                var p = _base + baseOffset + 2 * block;
                offset = (uint)(p[0] | (p[1] << 8));
            }
            else
            {
                if (!Fits(baseOffset + 4 * block, 4))
                    return false;
                offset = ReadU32(_base + baseOffset + 4 * block);
            }

            offset += baseOffset;
            for (var bit = ArrayBlockSize >> 1; bit > 0; bit >>= 1)
            {
                if (!TryDecodeUnsigned(offset, out var value, out var next))
                    return false;

                if ((index & bit) != 0)
                {
                    if ((value & 2) != 0)
                    {
                        offset += value >> 2;
                        continue;
                    }
                }
                else if ((value & 1) != 0)
                {
                    offset = next;
                    continue;
                }

                if ((value & 3) == 0 && (value >> 2) == (index & (ArrayBlockSize - 1)))
                    return TryElement(next, out elementOffset);

                return false;
            }

            return TryElement(offset, out elementOffset);
        }

        // An element holds at least one byte, so its offset must be inside the blob; a jump in a corrupt
        // tree could point past it.
        private bool TryElement(uint offset, out uint elementOffset)
        {
            elementOffset = offset < _size ? offset : 0;
            return offset < _size;
        }

        // InterfaceDispatchCellInfoSectionNode stores an entry only for the first cell of each target method
        // and every 100th cell after it; Dispatch.GetDispatchCellInfo walks back to the nearest stored one.
        // Each entry is (index into the native references table of the interface type, interface slot).
        public bool TryGetInterfaceCellInfo(uint cellIndex, out uint interfaceTypeIndex, out uint slot)
        {
            interfaceTypeIndex = 0;
            slot = 0;
            var index = cellIndex;
            uint element;
            while (!TryGetArrayElement(0, index, out element))
            {
                if (index == 0)
                    return false;
                index--;
            }

            return TryDecodeUnsigned(element, out interfaceTypeIndex, out var next)
                && TryDecodeUnsigned(next, out slot, out _);
        }

        private bool Fits(uint offset, uint length) => offset <= _size && length <= _size - offset;

        private static uint ReadU32(byte* p) => p[0] | ((uint)p[1] << 8) | ((uint)p[2] << 16) | ((uint)p[3] << 24);
    }
}
