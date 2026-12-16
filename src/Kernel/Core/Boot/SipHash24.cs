namespace DotKernel.Core.Boot
{
    // SipHash-2-4 (Aumasson and Bernstein, "SipHash: a fast short-input PRF", 2012): a keyed 64-bit hash,
    // fed byte by byte. The kernel uses it to compress entropy samples of uneven quality into one value.
    // Pure: compiled into the kernel and into tests/Host, which checks it against the reference vectors.
    internal struct SipHash24
    {
        private ulong _v0;
        private ulong _v1;
        private ulong _v2;
        private ulong _v3;
        private ulong _tail;
        private int _tailBytes;
        private ulong _length;

        public SipHash24(ulong key0, ulong key1)
        {
            _v0 = key0 ^ 0x736F_6D65_7073_6575;
            _v1 = key1 ^ 0x646F_7261_6E64_6F6D;
            _v2 = key0 ^ 0x6C79_6765_6E65_7261;
            _v3 = key1 ^ 0x7465_6462_7974_6573;
            _tail = 0;
            _tailBytes = 0;
            _length = 0;
        }

        public void AppendByte(byte value)
        {
            _tail |= (ulong)value << (8 * _tailBytes);
            _tailBytes++;
            _length++;
            if (_tailBytes == 8)
            {
                Compress(_tail);
                _tail = 0;
                _tailBytes = 0;
            }
        }

        // Eight bytes, least significant first.
        public void AppendUInt64(ulong value)
        {
            for (var i = 0; i < 8; i++)
                AppendByte((byte)(value >> (8 * i)));
        }

        public ulong Finish()
        {
            Compress(((_length & 0xFF) << 56) | _tail);
            _v2 ^= 0xFF;
            for (var i = 0; i < 4; i++)
                Round();
            return _v0 ^ _v1 ^ _v2 ^ _v3;
        }

        private void Compress(ulong message)
        {
            _v3 ^= message;
            Round();
            Round();
            _v0 ^= message;
        }

        private void Round()
        {
            _v0 += _v1;
            _v1 = RotateLeft(_v1, 13);
            _v1 ^= _v0;
            _v0 = RotateLeft(_v0, 32);
            _v2 += _v3;
            _v3 = RotateLeft(_v3, 16);
            _v3 ^= _v2;
            _v0 += _v3;
            _v3 = RotateLeft(_v3, 21);
            _v3 ^= _v0;
            _v2 += _v1;
            _v1 = RotateLeft(_v1, 17);
            _v1 ^= _v2;
            _v2 = RotateLeft(_v2, 32);
        }

        private static ulong RotateLeft(ulong value, int bits) => (value << bits) | (value >> (64 - bits));
    }
}
