#nullable enable

using System;

namespace DotOS.Crypto
{
    /// <summary>
    /// Argon2id, version 19 (RFC 9106): a hash of a password that takes a chosen amount of memory and time, so that guessing is expensive for whoever got the hash. The
    /// first half of the first pass touches memory in an order that does not depend on the password. The lanes are computed one after the other.
    /// </summary>
    public static class Argon2id
    {
        public const int MinSaltBytes = 8;
        public const int MinTagBytes = 4;

        private const int Version = 19;
        private const int Type = 2;
        private const int BlockWords = 128;
        private const int BlockBytes = 1024;
        private const int Slices = 4;
        private const int StartBytes = Blake2b.MaxHashBytes;
        private const int WordBytes = 8;

        /// <summary>False, and nothing in <paramref name="tag"/>, when a length or a cost is out of its range.</summary>
        /// <param name="kibibytes">The memory, at least 8 for each lane.</param>
        /// <param name="passes">How often all of it is gone through.</param>
        /// <param name="tag">The hash; its length is part of what is hashed.</param>
        /// <param name="secret">A key that is kept elsewhere than the hash; empty for none.</param>
        /// <param name="associated">Something else that the hash belongs to; empty for none.</param>
        public static bool TryHash(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int kibibytes, int passes, int lanes, Span<byte> tag,
            ReadOnlySpan<byte> secret = default, ReadOnlySpan<byte> associated = default)
        {
            if (lanes < 1 || lanes > 255 || passes < 1 || kibibytes < 8 * lanes || kibibytes > int.MaxValue / BlockBytes || salt.Length < MinSaltBytes || tag.Length < MinTagBytes)
                return false;
            var start = new byte[StartBytes + 2 * sizeof(uint)];
            var first = new Blake2b(StartBytes);
            Append(first, lanes);
            Append(first, tag.Length);
            Append(first, kibibytes);
            Append(first, passes);
            Append(first, Version);
            Append(first, Type);
            AppendWithLength(first, password);
            AppendWithLength(first, salt);
            AppendWithLength(first, secret);
            AppendWithLength(first, associated);
            first.Finish(start);

            new Filling(kibibytes, passes, lanes).Run(start, tag);
            Array.Clear(start, 0, start.Length);
            return true;
        }

        private static void Append(Blake2b hash, int value)
        {
            var bytes = new byte[sizeof(uint)];
            LittleEndian.Write32(bytes, (uint)value);
            hash.Append(bytes);
        }

        private static void AppendWithLength(Blake2b hash, ReadOnlySpan<byte> data)
        {
            Append(hash, data.Length);
            hash.Append(data);
        }

        // H' (section 3.3): a hash of any length.
        private static void HashLong(ReadOnlySpan<byte> data, Span<byte> into)
        {
            var first = new Blake2b(Math.Min(into.Length, Blake2b.MaxHashBytes));
            Append(first, into.Length);
            first.Append(data);
            if (into.Length <= Blake2b.MaxHashBytes)
            {
                first.Finish(into);
                return;
            }

            const int half = Blake2b.MaxHashBytes / 2;
            var last = new byte[Blake2b.MaxHashBytes];
            first.Finish(last);
            while (true)
            {
                last.AsSpan(0, half).CopyTo(into);
                into = into.Slice(half);
                var next = new Blake2b(Math.Min(into.Length, Blake2b.MaxHashBytes));
                next.Append(last);
                if (into.Length <= Blake2b.MaxHashBytes)
                {
                    next.Finish(into);
                    Array.Clear(last, 0, last.Length);
                    return;
                }

                next.Finish(last);
            }
        }

        // One computation, with its memory: a matrix of blocks, one row for each lane.
        private sealed class Filling
        {
            private readonly ulong[] _memory;
            private readonly ulong[] _mixed = new ulong[BlockWords];
            private readonly ulong[] _addresses = new ulong[BlockWords];
            private readonly ulong[] _input = new ulong[BlockWords];
            private readonly ulong[] _none = new ulong[BlockWords];
            private readonly ulong[] _square = new ulong[16];
            private readonly int _passes;
            private readonly int _lanes;
            private readonly int _segment;                  // blocks of a lane in one slice
            private readonly int _lane;                     // blocks of a lane

            public Filling(int kibibytes, int passes, int lanes)
            {
                _passes = passes;
                _lanes = lanes;
                _segment = kibibytes / (Slices * lanes);
                _lane = _segment * Slices;
                _memory = new ulong[_lane * lanes * BlockWords];
            }

            public void Run(byte[] start, Span<byte> tag)
            {
                var bytes = new byte[BlockBytes];
                for (var lane = 0; lane < _lanes; lane++)
                {
                    for (var column = 0; column < 2; column++)
                    {
                        LittleEndian.Write32(start.AsSpan(StartBytes), (uint)column);
                        LittleEndian.Write32(start.AsSpan(StartBytes + sizeof(uint)), (uint)lane);
                        HashLong(start, bytes);
                        var block = Block(lane * _lane + column);
                        for (var i = 0; i < BlockWords; i++)
                            block[i] = LittleEndian.Read64(bytes.AsSpan(i * WordBytes));
                    }
                }

                for (var pass = 0; pass < _passes; pass++)
                {
                    for (var slice = 0; slice < Slices; slice++)
                    {
                        for (var lane = 0; lane < _lanes; lane++)
                            FillSegment(pass, slice, lane);
                    }
                }

                var last = Block(_lane - 1);
                for (var lane = 1; lane < _lanes; lane++)
                {
                    var other = Block(lane * _lane + _lane - 1);
                    for (var i = 0; i < BlockWords; i++)
                        last[i] ^= other[i];
                }

                for (var i = 0; i < BlockWords; i++)
                    LittleEndian.Write64(bytes.AsSpan(i * WordBytes), last[i]);
                HashLong(bytes, tag);
                Array.Clear(bytes, 0, bytes.Length);
                Array.Clear(_memory, 0, _memory.Length);
                Array.Clear(_mixed, 0, _mixed.Length);
                Array.Clear(_square, 0, _square.Length);
            }

            private Span<ulong> Block(int index) => _memory.AsSpan(index * BlockWords, BlockWords);

            private void FillSegment(int pass, int slice, int lane)
            {
                var hidesOrder = pass == 0 && slice < Slices / 2;
                if (hidesOrder)
                {
                    Array.Clear(_input, 0, _input.Length);
                    _input[0] = (uint)pass;
                    _input[1] = (uint)lane;
                    _input[2] = (uint)slice;
                    _input[3] = (uint)(_lane * _lanes);
                    _input[4] = (uint)_passes;
                    _input[5] = Type;
                }

                for (var i = 0; i < _segment; i++)
                {
                    if (hidesOrder && i % BlockWords == 0)
                        NextAddresses();
                    if (pass == 0 && slice == 0 && i < 2)
                        continue;                           // made before
                    var column = slice * _segment + i;
                    var before = Block(lane * _lane + (column == 0 ? _lane - 1 : column - 1));
                    var chosen = hidesOrder ? _addresses[i % BlockWords] : before[0];
                    var from = pass == 0 && slice == 0 ? lane : (int)((uint)(chosen >> 32) % (uint)_lanes);
                    Compress(before, Block(from * _lane + ColumnFor((uint)chosen, pass, slice, i, from == lane)), Block(lane * _lane + column), pass != 0);
                }
            }

            private void NextAddresses()
            {
                _input[6]++;
                Compress(_none, _input, _addresses, false);
                Compress(_none, _addresses, _addresses, false);
            }

            // Section 3.4.2: which block of its lane is looked at.
            private int ColumnFor(uint chosen, int pass, int slice, int i, bool isSameLane)
            {
                // Those that are finished: in the first pass the slices before this one, and later all but this one.
                var count = pass == 0 ? slice * _segment : _lane - _segment;
                if (isSameLane)
                    count += i - 1;
                else if (i == 0)
                    count--;
                var x = (ulong)chosen * chosen >> 32;
                var back = (int)((ulong)(uint)count * x >> 32);
                var begin = pass == 0 ? 0 : (slice + 1) % Slices * _segment;
                return (begin + count - 1 - back) % _lane;
            }

            // Function G (section 3.5). `into` may be one of the others.
            private void Compress(ReadOnlySpan<ulong> x, ReadOnlySpan<ulong> y, Span<ulong> into, bool keepsOld)
            {
                Span<ulong> z = _mixed;
                for (var i = 0; i < BlockWords; i++)
                {
                    var mixed = x[i] ^ y[i];
                    z[i] = mixed;
                    into[i] = keepsOld ? into[i] ^ mixed : mixed;
                }

                for (var row = 0; row < BlockWords; row += 16)
                    Permute(z.Slice(row, 16), 1);
                for (var column = 0; column < 16; column += 2)
                    Permute(z.Slice(column), 8);
                for (var i = 0; i < BlockWords; i++)
                    into[i] ^= z[i];
            }

            // Permutation P (section 3.6) of eight pairs of words, `apart` pairs from one to the next.
            private void Permute(Span<ulong> words, int apart)
            {
                var step = 2 * apart;
                var v = _square;
                for (var i = 0; i < 8; i++)
                {
                    v[2 * i] = words[i * step];
                    v[2 * i + 1] = words[i * step + 1];
                }

                Mix(ref v[0], ref v[4], ref v[8], ref v[12]);
                Mix(ref v[1], ref v[5], ref v[9], ref v[13]);
                Mix(ref v[2], ref v[6], ref v[10], ref v[14]);
                Mix(ref v[3], ref v[7], ref v[11], ref v[15]);
                Mix(ref v[0], ref v[5], ref v[10], ref v[15]);
                Mix(ref v[1], ref v[6], ref v[11], ref v[12]);
                Mix(ref v[2], ref v[7], ref v[8], ref v[13]);
                Mix(ref v[3], ref v[4], ref v[9], ref v[14]);
                for (var i = 0; i < 8; i++)
                {
                    words[i * step] = v[2 * i];
                    words[i * step + 1] = v[2 * i + 1];
                }
            }

            private static void Mix(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
            {
                a = Added(a, b);
                d = Blake2b.RotatedRight(d ^ a, 32);
                c = Added(c, d);
                b = Blake2b.RotatedRight(b ^ c, 24);
                a = Added(a, b);
                d = Blake2b.RotatedRight(d ^ a, 16);
                c = Added(c, d);
                b = Blake2b.RotatedRight(b ^ c, 63);
            }

            private static ulong Added(ulong a, ulong b) => a + b + 2 * ((ulong)(uint)a * (uint)b);
        }
    }
}
