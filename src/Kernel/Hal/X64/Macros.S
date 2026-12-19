/*
 * Assembler loops for runs of registers (#114): each writes one instruction per register, so a run of pushes, pops,
 * saves or loads is one line in the source. Included by the files that use them; on its own it assembles to nothing.
 */
#ifndef DK_X64_MACROS_S
#define DK_X64_MACROS_S

/* WITH op, reg...: "op reg" for each register (push and pop). */
    .macro WITH op, regs:vararg
    .irp reg, \regs
    \op \reg
    .endr
    .endm

/* FROM op, source, reg...: "op source, reg" for each register (one value into many). */
    .macro FROM op, source, regs:vararg
    .irp reg, \regs
    \op \source, \reg
    .endr
    .endm

/* PUSH_CFI reg... and POP_CFI reg...: push or pop each register, telling the unwinder the frame grew or shrank by 8. */
    .macro PUSH_CFI regs:vararg
    .irp reg, \regs
    push \reg
    .cfi_adjust_cfa_offset 8
    .endr
    .endm

    .macro POP_CFI regs:vararg
    .irp reg, \regs
    pop \reg
    .cfi_adjust_cfa_offset -8
    .endr
    .endm

/* STORE_EACH op, base, offset, reg...: "op reg, offset(base)" for each register, offset growing by 8 each time. */
    .macro STORE_EACH op, base, offset, regs:vararg
    .set .Leach_offset, \offset
    .irp reg, \regs
    \op \reg, .Leach_offset(\base)
    .set .Leach_offset, .Leach_offset + 8
    .endr
    .endm

/* LOAD_EACH op, base, offset, reg...: "op offset(base), reg" for each register, offset growing by 8 each time. */
    .macro LOAD_EACH op, base, offset, regs:vararg
    .set .Leach_offset, \offset
    .irp reg, \regs
    \op .Leach_offset(\base), \reg
    .set .Leach_offset, .Leach_offset + 8
    .endr
    .endm

/* LEAF_CFI name, "instruction": a global function of that one instruction and a return, with the CFI the panic's
   unwinder reads (.cfi_startproc's default rule covers a function that never moves rsp). */
    .macro LEAF_CFI name, instruction
    .global \name
    .type \name, @function
\name:
    .cfi_startproc
    \instruction
    ret
    .cfi_endproc
    .size \name, . - \name
    .endm

#endif
