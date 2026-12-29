using System.Runtime.CompilerServices;

namespace System
{
    // The JIT calls these for block copies and initialisation (struct copies, zeroing locals), so they
    // must be correct and must not themselves compile to calls back into these helpers.
    //
    // They work in words, and every word that they read or write is aligned: riscv64 need not take others, and
    // arm64 does not in device memory. So a copy between places that lie differently within a word reads whole
    // words and joins their parts (#88). Such a word can have bytes beyond the source in it, never beyond its page.
    internal static unsafe class SpanHelpers
    {
        private const nuint WordBytes = 8;
        private const nuint Fours = 4 * WordBytes;

        // Below this the preparations cost more than they save.
        private const nuint LeastBytes = 3 * WordBytes;

        internal static void Memmove(ref byte destination, ref byte source, nuint length)
        {
            if (Unsafe.AreSame(ref destination, ref source) || length == 0)
                return;

            // Forwards unless that would overwrite what is still to be read.
            var ahead = (nuint)Unsafe.AsPointer(ref destination) - (nuint)Unsafe.AsPointer(ref source);
            if (ahead >= length)
                Forwards(ref destination, ref source, length);
            else
                Backwards(ref destination, ref source, length, ahead % WordBytes == 0);
        }

        internal static void Fill(ref byte destination, byte value, nuint length)
        {
            nuint i = 0;
            if (length >= LeastBytes)
            {
                for (; !IsAligned(ref destination, i); i++)
                    Unsafe.AddByteOffset(ref destination, i) = value;
                var word = value * 0x0101_0101_0101_0101UL;
                for (; length - i >= Fours; i += Fours)
                {
                    Word(ref destination, i) = word;
                    Word(ref destination, i + WordBytes) = word;
                    Word(ref destination, i + 2 * WordBytes) = word;
                    Word(ref destination, i + 3 * WordBytes) = word;
                }

                for (; length - i >= WordBytes; i += WordBytes)
                    Word(ref destination, i) = word;
            }

            for (; i < length; i++)
                Unsafe.AddByteOffset(ref destination, i) = value;
        }

        internal static void ClearWithoutReferences(ref byte destination, nuint length)
            => Fill(ref destination, 0, length);

        private static void Forwards(ref byte destination, ref byte source, nuint length)
        {
            nuint i = 0;
            if (length >= LeastBytes)
            {
                for (; !IsAligned(ref destination, i); i++)
                    Unsafe.AddByteOffset(ref destination, i) = Unsafe.AddByteOffset(ref source, i);
                var before = (nuint)Unsafe.AsPointer(ref Unsafe.AddByteOffset(ref source, i)) % WordBytes;
                if (before == 0)
                {
                    for (; length - i >= Fours; i += Fours)
                    {
                        Word(ref destination, i) = Word(ref source, i);
                        Word(ref destination, i + WordBytes) = Word(ref source, i + WordBytes);
                        Word(ref destination, i + 2 * WordBytes) = Word(ref source, i + 2 * WordBytes);
                        Word(ref destination, i + 3 * WordBytes) = Word(ref source, i + 3 * WordBytes);
                    }

                    for (; length - i >= WordBytes; i += WordBytes)
                        Word(ref destination, i) = Word(ref source, i);
                }
                else
                {
                    // Each word there is the end of one word here and the start of the next, the lowest byte first.
                    var down = (int)before * 8;
                    var up = 64 - down;
                    var held = Word(ref source, i - before);
                    for (; length - i >= WordBytes; i += WordBytes)
                    {
                        var next = Word(ref source, i - before + WordBytes);
                        Word(ref destination, i) = held >> down | next << up;
                        held = next;
                    }
                }
            }

            for (; i < length; i++)
                Unsafe.AddByteOffset(ref destination, i) = Unsafe.AddByteOffset(ref source, i);
        }

        private static void Backwards(ref byte destination, ref byte source, nuint length, bool isAlike)
        {
            var i = length;
            if (isAlike && length >= LeastBytes)
            {
                for (; !IsAligned(ref destination, i); i--)
                    Unsafe.AddByteOffset(ref destination, i - 1) = Unsafe.AddByteOffset(ref source, i - 1);
                for (; i >= WordBytes; i -= WordBytes)
                    Word(ref destination, i - WordBytes) = Word(ref source, i - WordBytes);
            }

            for (; i > 0; i--)
                Unsafe.AddByteOffset(ref destination, i - 1) = Unsafe.AddByteOffset(ref source, i - 1);
        }

        private static bool IsAligned(ref byte start, nuint offset) => (nuint)Unsafe.AsPointer(ref Unsafe.AddByteOffset(ref start, offset)) % WordBytes == 0;

        private static ref ulong Word(ref byte start, nuint offset) => ref Unsafe.As<byte, ulong>(ref Unsafe.AddByteOffset(ref start, offset));
    }
}
