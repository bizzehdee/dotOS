namespace DotKernel.Hal.Dwarf
{
    // Runs the CIE's and an FDE's call frame instructions up to a pc, leaving the row that applies at
    // that pc in the workspace (DWARF 5, 6.4.2). Expressions are not supported: a program that uses
    // one fails, as does any register outside CallFrameRow's range. Pure: compiled into the kernel and
    // into tests/Host.
    internal static unsafe class CfaProgram
    {
        private const byte PrimaryMask = 0xC0;
        private const byte OperandMask = 0x3F;
        private const byte AdvanceLoc = 0x40;
        private const byte Offset = 0x80;
        private const byte Restore = 0xC0;

        private const byte Nop = 0x00;
        private const byte SetLoc = 0x01;
        private const byte AdvanceLoc1 = 0x02;
        private const byte AdvanceLoc2 = 0x03;
        private const byte AdvanceLoc4 = 0x04;
        private const byte OffsetExtended = 0x05;
        private const byte RestoreExtended = 0x06;
        private const byte Undefined = 0x07;
        private const byte SameValue = 0x08;
        private const byte Register = 0x09;
        private const byte RememberState = 0x0A;
        private const byte RestoreState = 0x0B;
        private const byte DefCfa = 0x0C;
        private const byte DefCfaRegister = 0x0D;
        private const byte DefCfaOffset = 0x0E;
        private const byte OffsetExtendedSf = 0x11;
        private const byte DefCfaSf = 0x12;
        private const byte DefCfaOffsetSf = 0x13;
        private const byte ValOffset = 0x14;
        private const byte ValOffsetSf = 0x15;
        private const byte GnuArgsSize = 0x2E;
        private const byte GnuNegativeOffsetExtended = 0x2F;

        // Runs a program to its end: the CIE's initial instructions apply from the FDE's first byte.
        // Spelled out because the kernel's corlib has no ulong.MaxValue.
        private const ulong NoStop = 0xFFFF_FFFF_FFFF_FFFF;

        public static bool TryRun(in FrameDescription description, ulong pc, UnwindWorkspace* workspace)
        {
            workspace->Current = default;
            workspace->Initial = default;
            workspace->SavedCount = 0;
            var location = description.PcBegin;
            if (!TryExecute(description, description.InitialInstructions, description.InitialInstructionsEnd,
                    NoStop, ref location, workspace))
                return false;

            workspace->Initial = workspace->Current;
            location = description.PcBegin;
            return TryExecute(description, description.Instructions, description.InstructionsEnd, pc, ref location, workspace);
        }

        private static bool TryExecute(
            in FrameDescription description, byte* start, byte* end, ulong pc, ref ulong location, UnwindWorkspace* workspace)
        {
            var reader = new DwarfReader(start, end);
            var row = &workspace->Current;
            while (!reader.AtEnd)
            {
                if (!reader.TryReadU8(out var opcode))
                    return false;

                ulong register;
                ulong unsignedValue;
                long signedValue;
                switch (opcode & PrimaryMask)
                {
                    case AdvanceLoc:
                        if (Advance(ref location, (ulong)(opcode & OperandMask), description, pc))
                            return true;
                        continue;
                    case Offset:
                        register = (ulong)(opcode & OperandMask);
                        if (!reader.TryReadUleb128(out unsignedValue) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.Offset, (long)unsignedValue * description.DataAlignment);
                        continue;
                    case Restore:
                        register = (ulong)(opcode & OperandMask);
                        if (!InRange(register))
                            return false;
                        row->Set(register, workspace->Initial.GetRule(register), workspace->Initial.GetOperand(register));
                        continue;
                }

                switch (opcode)
                {
                    case Nop:
                        break;
                    case GnuArgsSize:
                        // The size of outgoing arguments; it does not change any rule.
                        if (!reader.TryReadUleb128(out _))
                            return false;
                        break;
                    case SetLoc:
                        if (!reader.TryReadEncoded(description.PointerEncoding, out var newLocation))
                            return false;
                        if (newLocation > pc)
                            return true;
                        location = newLocation;
                        break;
                    case AdvanceLoc1:
                        if (!reader.TryReadU8(out var delta1))
                            return false;
                        if (Advance(ref location, delta1, description, pc))
                            return true;
                        break;
                    case AdvanceLoc2:
                        if (!reader.TryReadU16(out var delta2))
                            return false;
                        if (Advance(ref location, delta2, description, pc))
                            return true;
                        break;
                    case AdvanceLoc4:
                        if (!reader.TryReadU32(out var delta4))
                            return false;
                        if (Advance(ref location, delta4, description, pc))
                            return true;
                        break;
                    case OffsetExtended:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadUleb128(out unsignedValue) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.Offset, (long)unsignedValue * description.DataAlignment);
                        break;
                    case OffsetExtendedSf:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadSleb128(out signedValue) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.Offset, signedValue * description.DataAlignment);
                        break;
                    case GnuNegativeOffsetExtended:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadUleb128(out unsignedValue) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.Offset, -(long)unsignedValue * description.DataAlignment);
                        break;
                    case ValOffset:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadUleb128(out unsignedValue) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.ValueOffset, (long)unsignedValue * description.DataAlignment);
                        break;
                    case ValOffsetSf:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadSleb128(out signedValue) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.ValueOffset, signedValue * description.DataAlignment);
                        break;
                    case RestoreExtended:
                        if (!reader.TryReadUleb128(out register) || !InRange(register))
                            return false;
                        row->Set(register, workspace->Initial.GetRule(register), workspace->Initial.GetOperand(register));
                        break;
                    case Undefined:
                        if (!reader.TryReadUleb128(out register) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.Undefined, 0);
                        break;
                    case SameValue:
                        if (!reader.TryReadUleb128(out register) || !InRange(register))
                            return false;
                        row->Set(register, RegisterRule.SameValue, 0);
                        break;
                    case Register:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadUleb128(out unsignedValue)
                            || !InRange(register) || !InRange(unsignedValue))
                            return false;
                        row->Set(register, RegisterRule.Register, (long)unsignedValue);
                        break;
                    case RememberState:
                        if (workspace->SavedCount == UnwindWorkspace.StateStackDepth)
                            return false;
                        (&workspace->Saved0)[workspace->SavedCount++] = *row;
                        break;
                    case RestoreState:
                        if (workspace->SavedCount == 0)
                            return false;
                        *row = (&workspace->Saved0)[--workspace->SavedCount];
                        break;
                    case DefCfa:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadUleb128(out unsignedValue) || !InRange(register))
                            return false;
                        row->CfaRegister = register;
                        row->CfaOffset = (long)unsignedValue;
                        break;
                    case DefCfaSf:
                        if (!reader.TryReadUleb128(out register) || !reader.TryReadSleb128(out signedValue) || !InRange(register))
                            return false;
                        row->CfaRegister = register;
                        row->CfaOffset = signedValue * description.DataAlignment;
                        break;
                    case DefCfaRegister:
                        if (!reader.TryReadUleb128(out register) || !InRange(register))
                            return false;
                        row->CfaRegister = register;
                        break;
                    case DefCfaOffset:
                        if (!reader.TryReadUleb128(out unsignedValue))
                            return false;
                        row->CfaOffset = (long)unsignedValue;
                        break;
                    case DefCfaOffsetSf:
                        if (!reader.TryReadSleb128(out signedValue))
                            return false;
                        row->CfaOffset = signedValue * description.DataAlignment;
                        break;
                    default:
                        // DW_CFA_def_cfa_expression, DW_CFA_expression, DW_CFA_val_expression and
                        // anything unknown.
                        return false;
                }
            }

            return true;
        }

        // Moves the location on by `delta` code units. True when that passes `pc`: the current row is
        // the one that applies.
        private static bool Advance(ref ulong location, ulong delta, in FrameDescription description, ulong pc)
        {
            var next = location + delta * description.CodeAlignment;
            if (next > pc || next < location)
                return true;
            location = next;
            return false;
        }

        private static bool InRange(ulong register) => register < CallFrameRow.RegisterCapacity;
    }
}
