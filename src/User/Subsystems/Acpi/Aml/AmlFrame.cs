#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    internal enum AmlFlow
    {
        Next,
        Break,
        Continue,
        Return,
    }

    /// <summary>One method, or one table's own code, being run: where it is, its scope, its locals and arguments.</summary>
    internal sealed class AmlFrame
    {
        private const int LocalCount = 8;
        private const int ArgumentCount = 7;

        public AmlFrame(byte[] code, int start, int end, AmlNode scope, AmlMethod? method, AmlTable? table)
        {
            Code = code;
            Position = start;
            End = end;
            Scope = scope;
            Method = method;
            Table = table;
        }

        public byte[] Code { get; }

        public int Position { get; set; }

        /// <summary>Where the block being run ends.</summary>
        public int End { get; set; }

        public AmlNode Scope { get; set; }

        /// <summary>Null for a table's own code.</summary>
        public AmlMethod? Method { get; }

        public AmlTable? Table { get; }

        public AmlSlot[] Locals { get; } = Slots(LocalCount, isArgument: false);

        public AmlSlot[] Arguments { get; } = Slots(ArgumentCount, isArgument: true);

        /// <summary>What the method made, which goes when it ends.</summary>
        public System.Collections.Generic.List<AmlNode>? Created { get; set; }

        public AmlFlow Flow { get; set; }

        public AmlObject? Result { get; set; }

        private static AmlSlot[] Slots(int count, bool isArgument)
        {
            var slots = new AmlSlot[count];
            for (var i = 0; i < count; i++)
                slots[i] = new AmlSlot(isArgument);
            return slots;
        }
    }
}
