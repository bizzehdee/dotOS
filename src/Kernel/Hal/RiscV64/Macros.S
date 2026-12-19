/*
 * Assembler loops for runs of registers (#114): each writes one instruction per register, so a run of saves, loads or
 * fills is one line in the source. Included by the files that use them; on its own it assembles to nothing.
 */
#ifndef DK_RISCV64_MACROS_S
#define DK_RISCV64_MACROS_S

/* EACH op, base, offset, reg...: "op reg, offset(base)" for each register, offset growing by 8 each time. */
    .macro EACH op, base, offset, regs:vararg
    EACH_BY 8, \op, \base, \offset, \regs
    .endm

/* EACH_DOWN: as EACH, offset falling by 8 each time (a restore in the reverse order of its save). */
    .macro EACH_DOWN op, base, offset, regs:vararg
    EACH_BY -8, \op, \base, \offset, \regs
    .endm

    .macro EACH_BY step, op, base, offset, regs:vararg
    .set .Leach_offset, \offset
    .irp reg, \regs
    \op \reg, .Leach_offset(\base)
    .set .Leach_offset, .Leach_offset + \step
    .endr
    .endm

/* WITH op, operand, reg...: "op reg, operand" for each register. */
    .macro WITH op, operand, regs:vararg
    .irp reg, \regs
    \op \reg, \operand
    .endr
    .endm

/* LEAF name, "instruction": a global function of that one instruction and a return. */
    .macro LEAF name, instruction
    .global \name
    .type \name, @function
\name:
    \instruction
    ret
    .size \name, . - \name
    .endm

#endif
