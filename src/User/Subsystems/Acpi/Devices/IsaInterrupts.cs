#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>
    /// Where the PC's 16 ISA interrupts arrive (#65): each at the line of its number, edge-triggered and active high, unless the MADT
    /// overrides it (ACPI 6.x, "Interrupt Source Override Structure").
    /// </summary>
    internal sealed class IsaInterrupts
    {
        public const int Count = 16;

        private const int FirstEntry = 44;
        private const byte OverrideType = 2;
        private const int OverrideBytes = 10;

        private const int PolarityMask = 0x3;
        private const int ActiveLow = 0x3;
        private const int TriggerMask = 0xC;
        private const int Level = 0xC;

        private readonly uint[] _lines = new uint[Count];
        private readonly int[] _flags = new int[Count];

        /// <param name="madt">The MADT; null on a machine without one.</param>
        public IsaInterrupts(byte[]? madt)
        {
            for (var i = 0; i < Count; i++)
                _lines[i] = (uint)i;
            // Each entry: its type, its length; an override then has the bus, the interrupt, the line and the flags.
            for (var at = FirstEntry; madt != null && at + 2 <= madt.Length && madt[at + 1] >= 2 && at + madt[at + 1] <= madt.Length; at += madt[at + 1])
            {
                if (madt[at] != OverrideType || madt[at + 1] < OverrideBytes || madt[at + 3] >= Count)
                    continue;
                _lines[madt[at + 3]] = AmlTables.ReadUInt32(madt, at + 4);
                _flags[madt[at + 3]] = madt[at + 8];
            }
        }

        /// <summary>The interrupt at its line. What the override does not say, the descriptor does.</summary>
        public Interrupt Map(Interrupt interrupt)
        {
            if (!interrupt.IsIsa || interrupt.Line >= Count)
                return interrupt;
            var flags = _flags[interrupt.Line];
            return new Interrupt(_lines[interrupt.Line], (flags & TriggerMask) == 0 ? interrupt.IsLevel : (flags & TriggerMask) == Level,
                (flags & PolarityMask) == 0 ? interrupt.IsActiveLow : (flags & PolarityMask) == ActiveLow, interrupt.IsShared, isIsa: false);
        }
    }
}
