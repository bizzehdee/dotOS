namespace DotKernel.Hal.Dwarf
{
    // One step of DWARF CFI unwinding: from a frame's registers to its caller's. Memory is read only
    // from the given stack range, 8 bytes at a time and 8-byte aligned, and the caller's stack pointer
    // must lie above the current one, so a corrupt stack ends the walk instead of faulting or looping.
    // Pure: compiled into the kernel and into tests/Host.
    internal static unsafe class CfiUnwinder
    {
        public static UnwindResult Step(
            in EhFrame ehFrame, UnwindRegisters* registers, ulong lookupPc, ulong stackPointerRegister,
            ulong stackLow, ulong stackHigh, UnwindWorkspace* workspace)
        {
            if (stackPointerRegister >= CallFrameRow.RegisterCapacity)
                return UnwindResult.Failed;
            if (!ehFrame.TryFind(lookupPc, out var description))
                return UnwindResult.NoFrameInformation;
            var returnAddressRegister = description.ReturnAddressRegister;
            if (returnAddressRegister >= CallFrameRow.RegisterCapacity)
                return UnwindResult.Failed;
            if (!CfaProgram.TryRun(description, lookupPc, workspace))
                return UnwindResult.Failed;

            var row = &workspace->Current;
            if (row->CfaRegister >= CallFrameRow.RegisterCapacity)
                return UnwindResult.Failed;
            var cfa = registers->Values[row->CfaRegister] + (ulong)row->CfaOffset;
            if (cfa < stackLow || cfa > stackHigh)
                return UnwindResult.Failed;

            var next = &workspace->Next;
            *next = *registers;
            for (ulong register = 0; register < CallFrameRow.RegisterCapacity; register++)
            {
                var operand = row->GetOperand(register);
                switch (row->GetRule(register))
                {
                    case RegisterRule.SameValue:
                        break;
                    case RegisterRule.Undefined:
                        if (register == returnAddressRegister)
                            return UnwindResult.Ended;
                        next->Values[register] = 0;
                        break;
                    case RegisterRule.Offset:
                        if (!TryReadStack(cfa + (ulong)operand, stackLow, stackHigh, out next->Values[register]))
                            return UnwindResult.Failed;
                        break;
                    case RegisterRule.ValueOffset:
                        next->Values[register] = cfa + (ulong)operand;
                        break;
                    case RegisterRule.Register:
                        next->Values[register] = registers->Values[(ulong)operand];
                        break;
                    default:
                        return UnwindResult.Failed;
                }
            }

            // The caller's stack pointer is the CFA, and its stack lies above this frame's.
            next->Values[stackPointerRegister] = cfa;
            if (cfa <= registers->Values[stackPointerRegister])
                return UnwindResult.Failed;

            *registers = *next;
            return UnwindResult.Stepped;
        }

        public static bool TryReadStack(ulong address, ulong stackLow, ulong stackHigh, out ulong value)
        {
            value = 0;
            if ((address & 7) != 0 || address < stackLow || stackHigh < sizeof(ulong) || address > stackHigh - sizeof(ulong))
                return false;
            value = *(ulong*)address;
            return true;
        }
    }
}
