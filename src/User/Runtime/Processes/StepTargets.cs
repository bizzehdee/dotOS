using System;

namespace DotOS.Processes
{
    /// <summary>
    /// Where a thread can be after its next instruction (#194), for a CPU that cannot step: riscv64 always. Also for a
    /// load-exclusive on arm64 and riscv64 (ldxr, lr), which goes with the store-exclusive that follows it: a trap between the two
    /// makes that store fail each time, so the whole sequence counts as one instruction. Pure: compiled into user images and tests/Host.
    /// </summary>
    internal struct StepTargets
    {
        /// <summary>The most places there can be: after the store, and where branches leave the sequence before it.</summary>
        public const int Most = 3;

        /// <summary>How much code from the pc on to give. A sequence longer than that is stepped instruction by instruction.</summary>
        public const int CodeBytes = MaxSequence * sizeof(uint);

        private const int MaxSequence = 16;

        private ulong _first;
        private ulong _second;
        private ulong _third;

        /// <summary>How many there are; 0 when the CPU's own step is right, or the code could not be read.</summary>
        public int Count { get; private set; }

        public ulong this[int index] => index == 0 ? _first : index == 1 ? _second : _third;

        public void FindArm64(ReadOnlySpan<byte> code, ulong pc)
        {
            if (code.Length < sizeof(uint) || !IsExclusive(Word(code, 0), load: true))
                return;
            for (var at = sizeof(uint); at + sizeof(uint) <= code.Length; at += sizeof(uint))
            {
                var instruction = Word(code, at);
                if (IsExclusive(instruction, load: false))
                {
                    EndSequence(pc, (ulong)at + sizeof(uint));
                    return;
                }

                // b.cond, cbz and cbnz hold 19 bits of distance in words, tbz and tbnz 14. Any other way out is none that such a loop has.
                long distance;
                if ((instruction & 0xFF00_0010) == 0x5400_0000 || (instruction & 0x7E00_0000) == 0x3400_0000)
                    distance = Signed(instruction >> 5, 19) * 4;
                else if ((instruction & 0x7E00_0000) == 0x3600_0000)
                    distance = Signed(instruction >> 5, 14) * 4;
                else if ((instruction & 0x1C00_0000) == 0x1400_0000)
                    break;
                else
                    continue;
                if (!TryAddExit(pc + (ulong)at + (ulong)distance))
                    break;
            }

            Count = 0;
        }

        /// <summary><paramref name="registers"/>: x0 to x31.</summary>
        public void FindRiscV(ReadOnlySpan<byte> code, ulong pc, ReadOnlySpan<ulong> registers)
        {
            if (code.Length < sizeof(ushort) || (Length(code, 0) == 4 && code.Length < sizeof(uint)))
                return;
            if (Length(code, 0) == 4 && IsReserved(Word(code, 0), 0b00010) && FindReserved(code, pc))
                return;
            Count = 0;
            TryAdd(Next(code, pc, registers));
        }

        /// <summary>Whether <paramref name="code"/> begins with riscv64's ecall.</summary>
        public static bool IsRiscVSystemCall(ReadOnlySpan<byte> code) => code.Length >= sizeof(uint) && Word(code, 0) == 0x73;

        // From an lr to after its sc; false when there is none soon.
        private bool FindReserved(ReadOnlySpan<byte> code, ulong pc)
        {
            for (var at = 4; at + sizeof(ushort) <= code.Length; at += Length(code, at))
            {
                var isLong = Length(code, at) == 4;
                if (isLong && at + sizeof(uint) > code.Length)
                    return false;
                if (isLong && IsReserved(Word(code, at), 0b00011))
                {
                    EndSequence(pc, (ulong)at + sizeof(uint));
                    return true;
                }

                switch (Classify(code.Slice(at), out var distance, out _, out _))
                {
                    case Flow.Branch when !TryAddExit(pc + (ulong)at + (ulong)distance):
                    case Flow.Jump:
                    case Flow.Indirect:
                        return false;
                }
            }

            return false;
        }

        private static ulong Next(ReadOnlySpan<byte> code, ulong pc, ReadOnlySpan<ulong> registers)
        {
            var following = pc + (ulong)Length(code, 0);
            switch (Classify(code, out var distance, out var first, out var second))
            {
                case Flow.Jump:
                    return pc + (ulong)distance;
                case Flow.Indirect:
                    return (Value(registers, first) + (ulong)distance) & ~1UL;
                case Flow.Branch:
                    var a = Value(registers, first);
                    var b = Value(registers, second);
                    return Holds(Condition(code), a, b) ? pc + (ulong)distance : following;
                default:
                    return following;
            }
        }

        private enum Flow
        {
            On,
            Jump,
            Indirect,
            Branch,
        }

        // What the instruction does to the pc: a distance from it, or from the first register. A branch compares the two registers.
        private static Flow Classify(ReadOnlySpan<byte> code, out long distance, out int first, out int second)
        {
            distance = 0;
            first = second = 0;
            if (Length(code, 0) == 4)
            {
                var i = Word(code, 0);
                first = (int)(i >> 15) & 31;
                second = (int)(i >> 20) & 31;
                switch (i & 0x7F)
                {
                    case 0x6F:                          // jal: imm[20|10:1|11|19:12]
                        distance = Signed(Bits(i, 31, 1, 20) | Bits(i, 21, 10, 1) | Bits(i, 20, 1, 11) | Bits(i, 12, 8, 12), 21);
                        return Flow.Jump;
                    case 0x67:                          // jalr
                        distance = Signed(i >> 20, 12);
                        return Flow.Indirect;
                    case 0x63:                          // beq …: imm[12|10:5] and imm[4:1|11]
                        distance = Signed(Bits(i, 31, 1, 12) | Bits(i, 25, 6, 5) | Bits(i, 8, 4, 1) | Bits(i, 7, 1, 11), 13);
                        return Flow.Branch;
                    default:
                        return Flow.On;
                }
            }

            uint c = Half(code, 0);
            switch ((c >> 13) << 2 | (c & 3))
            {
                case 0b101_01:                          // c.j: imm[11|4|9:8|10|6|7|3:1|5]
                    distance = Signed(Bits(c, 12, 1, 11) | Bits(c, 11, 1, 4) | Bits(c, 9, 2, 8) | Bits(c, 8, 1, 10) | Bits(c, 7, 1, 6)
                        | Bits(c, 6, 1, 7) | Bits(c, 3, 3, 1) | Bits(c, 2, 1, 5), 12);
                    return Flow.Jump;
                case 0b110_01:                          // c.beqz and c.bnez: imm[8|4:3] and imm[7:6|2:1|5]
                case 0b111_01:
                    distance = Signed(Bits(c, 12, 1, 8) | Bits(c, 10, 2, 3) | Bits(c, 5, 2, 6) | Bits(c, 3, 2, 1) | Bits(c, 2, 1, 5), 9);
                    first = 8 + ((int)(c >> 7) & 7);
                    return Flow.Branch;
                case 0b100_10 when (c & 0x7C) == 0 && (c & 0xF80) != 0:     // c.jr and c.jalr
                    first = (int)(c >> 7) & 31;
                    return Flow.Indirect;
                default:
                    return Flow.On;
            }
        }

        // funct3 of beq, bne, blt, bge, bltu or bgeu.
        private static uint Condition(ReadOnlySpan<byte> code) =>
            Length(code, 0) == 4 ? (Word(code, 0) >> 12) & 7 : (uint)(Half(code, 0) >> 13) & 1;

        private static bool Holds(uint condition, ulong a, ulong b) => condition switch
        {
            0 => a == b,
            1 => a != b,
            4 => (long)a < (long)b,
            5 => (long)a >= (long)b,
            6 => a < b,
            _ => a >= b,
        };

        // ldxr, ldaxr, ldxp and ldaxp, or their stores. casp shares the encoding, with the top bit clear where a pair has it set.
        private static bool IsExclusive(uint instruction, bool load) =>
            (instruction & 0x3FC0_0000) == (load ? 0x0840_0000u : 0x0800_0000u) && ((instruction & 1u << 21) == 0 || instruction >> 31 != 0);

        // lr.w, lr.d, sc.w and sc.d, by their funct5.
        private static bool IsReserved(uint instruction, uint operation) =>
            (instruction & 0x7F) == 0x2F && ((instruction >> 12) & 7) is 2 or 3 && instruction >> 27 == operation;

        // After the store, and only those branches that leave the sequence.
        private void EndSequence(ulong pc, ulong bytes)
        {
            var first = _first;
            var second = _second;
            var found = Count;
            Count = 0;
            TryAdd(pc + bytes);
            if (found > 0 && first - pc > bytes)
                TryAdd(first);
            if (found > 1 && second - pc > bytes)
                TryAdd(second);
        }

        // One place is for what comes after the store.
        private bool TryAddExit(ulong target) => TryAdd(target) && Count < Most;

        private bool TryAdd(ulong target)
        {
            for (var i = 0; i < Count; i++)
            {
                if (this[i] == target)
                    return true;
            }

            if (Count == Most)
                return false;
            if (Count == 0)
                _first = target;
            else if (Count == 1)
                _second = target;
            else
                _third = target;
            Count++;
            return true;
        }

        private static ulong Value(ReadOnlySpan<ulong> registers, int index) => index == 0 ? 0 : registers[index];

        private static int Length(ReadOnlySpan<byte> code, int at) => (code[at] & 3) == 3 ? 4 : 2;

        private static ushort Half(ReadOnlySpan<byte> code, int at) => (ushort)(code[at] | code[at + 1] << 8);

        private static uint Word(ReadOnlySpan<byte> code, int at) => Half(code, at) | (uint)Half(code, at + 2) << 16;

        // `count` bits from `from` on, moved to `to`.
        private static uint Bits(uint value, int from, int count, int to) => ((value >> from) & ((1u << count) - 1)) << to;

        private static long Signed(uint value, int bits) => (long)((ulong)value << (64 - bits)) >> (64 - bits);
    }
}
