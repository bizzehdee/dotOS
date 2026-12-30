using System;
using System.Runtime.Intrinsics;

namespace DotOS.Tests
{
    /// <summary>
    /// Puts many values through each operation of <see cref="Vector128"/> (#100) and gives one number for all results. The host's tests compile this against .NET's own type, and the
    /// guest's against the corlib's: the number has to be the same there on every architecture, with instructions and without.
    /// </summary>
    public static class VectorCheck
    {
        public const ulong Expected = 14833514397081505369;

        private const int Rounds = 500;

        public static ulong Run()
        {
            var bytes = new byte[33];
            var state = 0x9E37_79B9_7F4A_7C15UL;
            var sum = 14695981039346656037UL;
            for (var round = 0; round < Rounds; round++)
            {
                for (var i = 0; i < bytes.Length; i++)
                {
                    state ^= state << 13;
                    state ^= state >> 7;
                    state ^= state << 17;
                    // The ends of the range often: that is where carries and signs are.
                    bytes[i] = (state & 0x700) == 0 ? (byte)0 : (state & 0x700) == 0x100 ? (byte)0xFF : (byte)(state >> 32);
                }

                var one = Vector128.Create((ReadOnlySpan<byte>)bytes);
                var two = Vector128.Create(new ReadOnlySpan<byte>(bytes).Slice(17, 16));          // of no alignment
                Add(ref sum, one + two);
                Add(ref sum, one & two);
                Add(ref sum, one | ~two);
                Add(ref sum, Vector128.LessThan(one, two));
                Add(ref sum, Vector128.Create(bytes[0]));
                var lower = Vector128.WidenLower(one);
                var upper = Vector128.WidenUpper(one);
                Add(ref sum, lower.AsByte());
                Add(ref sum, (upper * Vector128.WidenLower(two)).AsByte());
                Add(ref sum, (one.AsUInt16() * two.AsUInt16() + Vector128.Create((ushort)(bytes[1] * 257))).AsByte());
                Add(ref sum, Vector128.Narrow(one.AsUInt16(), two.AsUInt16()));
                Add(ref sum, Vector128.LessThan(one.AsUInt16(), two.AsUInt16()).AsByte());
                Add(ref sum, (one.AsUInt16() >>> (round % 16)).AsByte());
                Add(ref sum, (one.AsUInt16() << (round % 16)).AsByte());
                Add(ref sum, (one.AsUInt16() >>> 8).AsByte());
                var words = one.AsUInt32();
                Add(ref sum, (words + two.AsUInt32()).AsByte());
                Add(ref sum, (words >>> 24).AsByte());
                Add(ref sum, (words << (round % 32)).AsByte());
                Add(ref sum, (words * Vector128.Create(0x0101_0101u)).AsByte());
                Add(ref sum, Vector128.LessThan(words, two.AsUInt32()).AsByte());
                Add(ref sum, one == two ? 1UL : 2UL);
                Add(ref sum, one != two ? 3UL : 4UL);
                Add(ref sum, (one & ~one) == Vector128<byte>.Zero ? 5UL : 6UL);
            }

            return sum;
        }

        private static void Add(ref ulong sum, Vector128<byte> vector)
        {
            var bytes = new byte[Vector128<byte>.Count];
            vector.CopyTo(new Span<byte>(bytes));
            foreach (var each in bytes)
                Add(ref sum, each);
        }

        private static void Add(ref ulong sum, ulong value) => sum = (sum ^ value) * 1099511628211UL;
    }
}
