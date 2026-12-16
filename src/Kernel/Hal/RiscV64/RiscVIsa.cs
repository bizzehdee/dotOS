namespace DotKernel.Hal.RiscV64
{
    // Parses the ISA a device tree gives a RISC-V hart, in either form the Linux bindings define:
    // "riscv,isa-extensions", a list of NUL-terminated lowercase names, or the older "riscv,isa", a string
    // such as "rv64imafdc_zicsr_zifencei_zba". The value comes from firmware, so a name longer than
    // MaxNameLength or a byte outside ASCII fails the parse; names the kernel does not use are ignored.
    // Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class RiscVIsa
    {
        public const int MaxNameLength = 32;

        public static bool TryParseExtensionList(byte* value, uint length, out RiscVExtension extensions)
        {
            extensions = RiscVExtension.None;
            uint start = 0;
            for (uint i = 0; i <= length; i++)
            {
                if (i < length && value[i] != 0)
                {
                    if (value[i] >= 0x80)
                        return false;
                    continue;
                }

                var nameLength = i - start;
                if (nameLength > MaxNameLength)
                    return false;
                if (nameLength > 0)
                    extensions |= FromName(value + start, nameLength);
                start = i + 1;
            }

            return true;
        }

        // "rv64" then single-letter extensions (each may carry a version such as "2p1"), then
        // multi-letter extensions separated by underscores. Before ISA spec 20191213, Zicsr and Zifencei
        // were part of I, and device trees of that age leave them out, so "i" here implies them.
        public static bool TryParseIsaString(byte* value, uint length, out RiscVExtension extensions)
        {
            extensions = RiscVExtension.None;
            while (length > 0 && value[length - 1] == 0)
                length--;
            if (length < 4 || Lower(value[0]) != 'r' || Lower(value[1]) != 'v' || value[2] != '6' || value[3] != '4')
                return false;

            uint i = 4;
            for (; i < length && value[i] != '_'; i++)
            {
                var letter = Lower(value[i]);
                if (value[i] >= 0x80)
                    return false;
                if (letter >= '0' && letter <= '9' || letter == 'p')
                    continue;
                if (letter == 'z' || letter == 's' || letter == 'x')
                    break;
                extensions |= letter switch
                {
                    'i' => RiscVExtension.I | RiscVExtension.Zicsr | RiscVExtension.Zifencei,
                    'g' => RiscVExtension.G,
                    'm' => RiscVExtension.M,
                    'a' => RiscVExtension.A,
                    'f' => RiscVExtension.F,
                    'd' => RiscVExtension.D,
                    'c' => RiscVExtension.C,
                    'v' => RiscVExtension.V,
                    _ => RiscVExtension.None,
                };
            }

            var start = i;
            for (; i <= length; i++)
            {
                if (i < length && value[i] != '_')
                {
                    if (value[i] >= 0x80)
                        return false;
                    continue;
                }

                var nameLength = i - start;
                if (nameLength > MaxNameLength)
                    return false;
                if (nameLength > 0)
                    extensions |= FromName(value + start, nameLength);
                start = i + 1;
            }

            return true;
        }

        private static RiscVExtension FromName(byte* name, uint length)
        {
            if (length == 1)
            {
                return Lower(name[0]) switch
                {
                    'i' => RiscVExtension.I,
                    'm' => RiscVExtension.M,
                    'a' => RiscVExtension.A,
                    'f' => RiscVExtension.F,
                    'd' => RiscVExtension.D,
                    'c' => RiscVExtension.C,
                    'v' => RiscVExtension.V,
                    _ => RiscVExtension.None,
                };
            }

            if (Is(name, length, "zicsr")) return RiscVExtension.Zicsr;
            if (Is(name, length, "zifencei")) return RiscVExtension.Zifencei;
            if (Is(name, length, "zba")) return RiscVExtension.Zba;
            if (Is(name, length, "zbb")) return RiscVExtension.Zbb;
            if (Is(name, length, "zbs")) return RiscVExtension.Zbs;
            if (Is(name, length, "zicond")) return RiscVExtension.Zicond;
            if (Is(name, length, "zicbom")) return RiscVExtension.Zicbom;
            if (Is(name, length, "zkr")) return RiscVExtension.Zkr;
            if (Is(name, length, "sstc")) return RiscVExtension.Sstc;
            if (Is(name, length, "svpbmt")) return RiscVExtension.Svpbmt;
            return RiscVExtension.None;
        }

        private static bool Is(byte* name, uint length, string expected)
        {
            if (length != (uint)expected.Length)
                return false;
            for (var i = 0; i < expected.Length; i++)
            {
                if (Lower(name[i]) != expected[i])
                    return false;
            }

            return true;
        }

        private static char Lower(byte value) => value >= 'A' && value <= 'Z' ? (char)(value + 32) : (char)value;
    }
}
