namespace DotKernel.Hal.X64
{
    // One I/O APIC (82093AA datasheet; ICH9 datasheet, "Advanced Programmable Interrupt Controller"):
    // registers reached through an index (IOREGSEL) and a 32-bit window (IOWIN). Redirection entry n
    // holds the low dword at 0x10 + 2n and the destination in the high dword at 0x11 + 2n.
    internal readonly struct IoApic
    {
        public const ulong MmioBytes = 0x20;

        private const ulong RegisterSelect = 0x00;
        private const ulong RegisterWindow = 0x10;
        private const uint RegisterVersion = 0x01;
        private const uint RedirectionTable = 0x10;
        private const uint EntryActiveLow = 1u << 13;
        private const uint EntryLevelTriggered = 1u << 15;
        private const uint EntryMasked = 1u << 16;
        private const int DestinationShift = 24;       // bits 63:56: the high dword's top byte

        private readonly ulong _mmio;

        public IoApic(ulong mmio, uint gsiBase, uint inputs)
        {
            _mmio = mmio;
            GsiBase = gsiBase;
            Inputs = inputs;
        }

        /// <summary>The I/O APIC whose registers are mapped at <paramref name="mmio"/>; its input count is read from it.</summary>
        public static IoApic Open(ulong mmio, uint gsiBase)
        {
            var probe = new IoApic(mmio, gsiBase, 0);
            return new IoApic(mmio, gsiBase, ((probe.Read(RegisterVersion) >> 16) & 0xFF) + 1);
        }

        public ulong Mmio => _mmio;

        public uint GsiBase { get; }

        public uint Inputs { get; }

        public bool Covers(uint gsi) => gsi >= GsiBase && gsi - GsiBase < Inputs;

        public void MaskAll()
        {
            for (uint input = 0; input < Inputs; input++)
                Mask(input);
        }

        public void Mask(uint input) => Write(RedirectionTable + 2 * input, EntryMasked);

        /// <summary>Fixed delivery of <paramref name="vector"/> to the APIC with <paramref name="apicId"/>, unmasked.</summary>
        public void Route(uint input, byte vector, bool activeLow, bool levelTriggered, uint apicId)
        {
            // The destination first, so the entry is never live with a stale one.
            Write(RedirectionTable + 2 * input + 1, apicId << DestinationShift);
            Write(RedirectionTable + 2 * input,
                vector | (activeLow ? EntryActiveLow : 0) | (levelTriggered ? EntryLevelTriggered : 0));
        }

        /// <summary>Both halves of an entry, as they are.</summary>
        public ulong ReadEntry(uint input) => Read(RedirectionTable + 2 * input) | (ulong)Read(RedirectionTable + 2 * input + 1) << 32;

        public void WriteEntry(uint input, ulong entry)
        {
            Write(RedirectionTable + 2 * input + 1, (uint)(entry >> 32));
            Write(RedirectionTable + 2 * input, (uint)entry);
        }

        private uint Read(uint register)
        {
            Instructions.MmioWrite32(_mmio + RegisterSelect, register);
            return Instructions.MmioRead32(_mmio + RegisterWindow);
        }

        private void Write(uint register, uint value)
        {
            Instructions.MmioWrite32(_mmio + RegisterSelect, register);
            Instructions.MmioWrite32(_mmio + RegisterWindow, value);
        }
    }
}
