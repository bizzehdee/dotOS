#nullable enable
namespace DotKernel.AcpiSubsystem.Sleep
{
    /// <summary>
    /// Finds how to turn the machine off without running the firmware's code (#68): looks through a table's bytes for
    /// <c>Name (_S5, Package ...)</c> with plain integers, which nearly all firmware has. For when that code cannot be run. It uses nothing of
    /// the interpreter, and only <c>\_S5</c> is looked for: another state may be declared under a condition, which this does not see.
    /// </summary>
    internal static class PowerOffSearch
    {
        private const byte NameOp = 0x08;
        private const byte RootPrefix = (byte)'\\';
        private const byte PackageOp = 0x12;
        private const byte ZeroOp = 0x00;
        private const byte OneOp = 0x01;
        private const byte BytePrefix = 0x0A;
        private const byte WordPrefix = 0x0B;
        private const byte DoubleWordPrefix = 0x0C;
        private const byte QuadWordPrefix = 0x0E;
        private const int HeaderBytes = 36;

        public static bool TryFind(byte[] table, out SleepType type)
        {
            for (var at = HeaderBytes; at < table.Length; at++)
            {
                if (table[at] == NameOp && TryRead(table, at + 1, out type))
                    return true;
            }

            type = default;
            return false;
        }

        private static bool TryRead(byte[] table, int at, out SleepType type)
        {
            type = default;
            if (at < table.Length && table[at] == RootPrefix)
                at++;
            if (table.Length - at < 7 || table[at] != '_' || table[at + 1] != 'S' || table[at + 2] != '5' || table[at + 3] != '_' || table[at + 4] != PackageOp)
                return false;
            // The package's length, whose first byte says how many follow it, then how many elements there are.
            at += 5;
            at += 1 + (table[at] >> 6);
            if (at >= table.Length)
                return false;
            var elements = table[at++];
            if (elements == 0 || !TryInteger(table, ref at, out var a))
                return false;
            return elements == 1 ? SleepType.TryMakeFromOne(a, out type) : TryInteger(table, ref at, out var b) && SleepType.TryMake(a, b, out type);
        }

        private static bool TryInteger(byte[] table, ref int at, out ulong value)
        {
            value = 0;
            if (at >= table.Length)
                return false;
            var bytes = 0;
            switch (table[at++])
            {
                case ZeroOp:
                    return true;
                case OneOp:
                    value = 1;
                    return true;
                case BytePrefix:
                    bytes = 1;
                    break;
                case WordPrefix:
                    bytes = 2;
                    break;
                case DoubleWordPrefix:
                    bytes = 4;
                    break;
                case QuadWordPrefix:
                    bytes = 8;
                    break;
                default:
                    return false;
            }

            if (table.Length - at < bytes)
                return false;
            for (var i = bytes - 1; i >= 0; i--)
                value = value << 8 | table[at + i];
            at += bytes;
            return true;
        }
    }
}
