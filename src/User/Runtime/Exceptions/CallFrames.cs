namespace DotOS.User.Runtime.Exceptions
{
    /// <summary>A method or funclet, as the call frame data describes it.</summary>
    internal unsafe struct CallFrameMethod
    {
        public ulong Start;
        public ulong End;

        /// <summary>ILC's description of the method's exception clauses; null for assembly.</summary>
        public byte* Description;

        internal byte* Instructions;
        internal byte* InstructionsEnd;
        internal byte* InitialInstructions;
        internal byte* InitialInstructionsEnd;
        internal ulong CodeFactor;
        internal long DataFactor;
        internal uint ReturnColumn;
    }

    /// <summary>
    /// Goes up a thread's stack one frame at a time (#120), by the image's own <c>.eh_frame</c> (DWARF 5, section 6.4, with the LSB's <c>.eh_frame_hdr</c> as an index). It
    /// knows what ILC writes, and refuses the rest. Pure: compiled into the user runtime and into tests/Host, where it reads the images that were built.
    /// </summary>
    internal unsafe struct CallFrames
    {
        private const byte RelativeSigned4 = 0x1B;          // DW_EH_PE_pcrel | DW_EH_PE_sdata4
        private const byte Unsigned4 = 0x03;                // DW_EH_PE_udata4
        private const byte IndexRelativeSigned4 = 0x3B;     // DW_EH_PE_datarel | DW_EH_PE_sdata4

        private const int MostSaved = 4;                    // DW_CFA_remember_state inside one another

        private byte* _index;
        private uint _count;
        private bool _isX64;
        private bool _isArm64;

        /// <summary>Takes the image's <c>.eh_frame_hdr</c>; false when it is not laid out as the linker does it.</summary>
        public bool Initialise(byte* index, ulong bytes, ushort machine)
        {
            _isX64 = machine == ImageMachine.X64;
            _isArm64 = machine == ImageMachine.Arm64;
            if (index == null || bytes < 12 || index[0] != 1 || index[1] != RelativeSigned4 || index[2] != Unsigned4 || index[3] != IndexRelativeSigned4)
                return false;
            _index = index;
            _count = *(uint*)(index + 8);
            return 12 + 8UL * _count <= bytes;
        }

        /// <summary>How many methods and funclets there are.</summary>
        public readonly uint Count => _count;

        /// <summary>Where the one with this number begins. They are sorted.</summary>
        public readonly ulong StartOf(uint number) => (ulong)(_index + ((int*)(_index + 12))[2 * number]);

        /// <summary>The method or funclet whose code holds <paramref name="address"/>.</summary>
        public readonly bool TryFind(ulong address, out CallFrameMethod method)
        {
            method = default;
            uint low = 0, high = _count;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (StartOf(middle) <= address)
                    low = middle + 1;
                else
                    high = middle;
            }

            return low != 0 && TryRead(_index + ((int*)(_index + 12))[2 * (low - 1) + 1], out method) && address >= method.Start && address < method.End;
        }

        // A frame description entry, and the common information entry it points back to.
        private static bool TryRead(byte* entry, out CallFrameMethod method)
        {
            method = default;
            var length = *(uint*)entry;
            if (length is 0 or uint.MaxValue)
                return false;
            var body = entry + 4;
            method.InstructionsEnd = body + length;
            var common = body - *(uint*)body;
            var commonLength = *(uint*)common;
            if (commonLength is 0 or uint.MaxValue)
                return false;
            method.InitialInstructionsEnd = common + 4 + commonLength;

            // "zR" or "zLR": where addresses and the description of clauses are relative to where they stand.
            var at = common + 8;
            if (*at++ != 1 || *at++ != 'z')
                return false;
            var hasDescription = *at == 'L';
            if (hasDescription)
                at++;
            if (*at++ != 'R' || *at++ != 0)
                return false;
            method.CodeFactor = ReadUnsigned(ref at);
            method.DataFactor = ReadSigned(ref at);
            method.ReturnColumn = *at++;
            var augmentation = ReadUnsigned(ref at);
            for (ulong i = 0; i < augmentation; i++)
            {
                if (at[i] != RelativeSigned4)
                    return false;
            }

            method.InitialInstructions = at + augmentation;

            at = body + 4;
            method.Start = (ulong)(at + *(int*)at);
            at += 4;
            method.End = method.Start + *(uint*)at;
            at += 4;
            augmentation = ReadUnsigned(ref at);
            if (hasDescription && augmentation >= 4)
                method.Description = at + *(int*)at;
            method.Instructions = at + augmentation;
            return true;
        }

        /// <summary>
        /// Turns the registers of a frame in <paramref name="method"/> into those of its caller. The stack lies between <paramref name="stackLow"/> and
        /// <paramref name="stackHigh"/>; nothing outside it is read. False when there is no caller, or the data says something unknown.
        /// </summary>
        /// <param name="authenticate">arm64: checks a signed return address against the stack pointer it was signed with.</param>
        public readonly bool TryUnwind(in CallFrameMethod method, ref FrameRegisters registers, ulong stackLow, ulong stackHigh, delegate*<ulong, ulong, ulong> authenticate)
        {
            var rows = stackalloc Row[MostSaved + 2];
            var row = &rows[0];
            row->Clear();
            var location = method.Start;
            // The address before the one that the call comes back to is in the call, and in the same place of the prologue.
            var target = registers.Pc - 1;
            if (!Run(method.InitialInstructions, method.InitialInstructionsEnd, method, rows, ref location, ulong.MaxValue, hasInitial: false))
                return false;
            rows[1] = *row;
            location = method.Start;
            if (!Run(method.Instructions, method.InstructionsEnd, method, rows, ref location, target, hasInitial: true))
                return false;

            fixed (ulong* values = registers.Values)
            {
                var frameAddress = values[row->FrameRegister] + (ulong)row->FrameOffset;
                if ((frameAddress & 7) != 0 || frameAddress < stackLow || frameAddress > stackHigh)
                    return false;
                var returnAddress = method.ReturnColumn < FrameRegisters.Count ? values[method.ReturnColumn] : 0;
                for (uint i = 0; i < FrameRegisters.Count; i++)
                {
                    if (!row->IsSaved(i))
                        continue;
                    var address = frameAddress + (ulong)(long)row->Offsets[i];
                    if (address < stackLow || address >= stackHigh)
                        return false;
                    var value = *(ulong*)address;
                    if (i == method.ReturnColumn)
                        returnAddress = value;
                    if (!_isX64 || i != method.ReturnColumn)
                        values[i] = value;
                }

                if (row->IsSigned)
                {
                    if (authenticate == null)
                        return false;
                    returnAddress = authenticate(returnAddress, frameAddress);
                    values[method.ReturnColumn] = returnAddress;
                }

                // The frame address is the stack pointer before the call, on all three.
                values[_isX64 ? 7 : _isArm64 ? 31 : 2] = frameAddress;
                registers.Pc = returnAddress;
                return returnAddress != 0;
            }
        }

        // How to find the caller's registers from one address of the code on.
        private struct Row
        {
            public uint FrameRegister;
            public long FrameOffset;
            public bool IsSigned;
            public fixed int Offsets[FrameRegisters.Count];
            public fixed uint Saved[FrameRegisters.Count / 32];

            public void Clear()
            {
                FrameRegister = 0;
                FrameOffset = 0;
                IsSigned = false;
                for (var i = 0; i < FrameRegisters.Count / 32; i++)
                    Saved[i] = 0;
            }

            public bool IsSaved(uint register) => (Saved[register / 32] >> (int)(register % 32) & 1) != 0;

            public void Save(uint register, long offset)
            {
                Offsets[register] = (int)offset;
                Saved[register / 32] |= 1u << (int)(register % 32);
            }

            public void Keep(uint register) => Saved[register / 32] &= ~(1u << (int)(register % 32));
        }

        // rows[0] is the current one, rows[1] what the common entry says, and the others what was put aside.
        private static bool Run(byte* at, byte* end, in CallFrameMethod method, Row* rows, ref ulong location, ulong target, bool hasInitial)
        {
            var row = &rows[0];
            var saved = 0;
            while (at < end)
            {
                var instruction = *at++;
                uint register;
                switch (instruction & 0xC0)
                {
                    case 0x40:                                      // DW_CFA_advance_loc
                        location += (ulong)(instruction & 0x3F) * method.CodeFactor;
                        if (location > target)
                            return true;
                        continue;
                    case 0x80:                                      // DW_CFA_offset
                        row->Save((uint)instruction & 0x3F, (long)ReadUnsigned(ref at) * method.DataFactor);
                        continue;
                    case 0xC0:                                      // DW_CFA_restore
                        if (!hasInitial)
                            return false;
                        Restore(rows, (uint)instruction & 0x3F);
                        continue;
                }

                switch (instruction)
                {
                    case 0x00:                                      // DW_CFA_nop
                        break;
                    case 0x02:                                      // DW_CFA_advance_loc1, 2 and 4
                    case 0x03:
                    case 0x04:
                        location += (instruction == 2 ? *at : instruction == 3 ? *(ushort*)at : *(uint*)at) * method.CodeFactor;
                        at += 1 << (instruction - 2);
                        if (location > target)
                            return true;
                        break;
                    case 0x05:                                      // DW_CFA_offset_extended
                        if (!TryReadRegister(ref at, out register))
                            return false;
                        row->Save(register, (long)ReadUnsigned(ref at) * method.DataFactor);
                        break;
                    case 0x06:                                      // DW_CFA_restore_extended
                        if (!hasInitial || !TryReadRegister(ref at, out register))
                            return false;
                        Restore(rows, register);
                        break;
                    case 0x07:                                      // DW_CFA_undefined: of the return address, and there is no caller
                        return false;
                    case 0x08:                                      // DW_CFA_same_value
                        if (!TryReadRegister(ref at, out register))
                            return false;
                        row->Keep(register);
                        break;
                    case 0x0A:                                      // DW_CFA_remember_state
                        if (saved == MostSaved)
                            return false;
                        rows[2 + saved++] = *row;
                        break;
                    case 0x0B:                                      // DW_CFA_restore_state
                        if (saved == 0)
                            return false;
                        *row = rows[2 + --saved];
                        break;
                    case 0x0C:                                      // DW_CFA_def_cfa
                        if (!TryReadRegister(ref at, out row->FrameRegister))
                            return false;
                        row->FrameOffset = (long)ReadUnsigned(ref at);
                        break;
                    case 0x0D:                                      // DW_CFA_def_cfa_register
                        if (!TryReadRegister(ref at, out row->FrameRegister))
                            return false;
                        break;
                    case 0x0E:                                      // DW_CFA_def_cfa_offset
                        row->FrameOffset = (long)ReadUnsigned(ref at);
                        break;
                    case 0x2D:                                      // DW_CFA_AARCH64_negate_ra_state
                        row->IsSigned = !row->IsSigned;
                        break;
                    default:
                        return false;
                }
            }

            return true;
        }

        private static void Restore(Row* rows, uint register)
        {
            if (rows[1].IsSaved(register))
                rows[0].Save(register, rows[1].Offsets[register]);
            else
                rows[0].Keep(register);
        }

        private static bool TryReadRegister(ref byte* at, out uint register)
        {
            register = (uint)ReadUnsigned(ref at);
            return register < FrameRegisters.Count;
        }

        // LEB128.
        private static ulong ReadUnsigned(ref byte* at)
        {
            ulong value = 0;
            for (var shift = 0; ; shift += 7)
            {
                var part = *at++;
                if (shift < 64)
                    value |= (ulong)(part & 0x7F) << shift;
                if (part < 0x80)
                    return value;
            }
        }

        private static long ReadSigned(ref byte* at)
        {
            long value = 0;
            var shift = 0;
            byte part;
            do
            {
                part = *at++;
                if (shift < 64)
                    value |= (long)(part & 0x7F) << shift;
                shift += 7;
            }
            while (part >= 0x80);
            return shift < 64 && (part & 0x40) != 0 ? value | -1L << shift : value;
        }
    }

    /// <summary>The ELF names of the architectures.</summary>
    internal static class ImageMachine
    {
        public const ushort X64 = 62;
        public const ushort Arm64 = 183;
        public const ushort RiscV = 243;
    }
}
