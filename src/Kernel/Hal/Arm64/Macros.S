/*
 * Assembler loops and macros for repeated shapes (#114): each writes one instruction per register, or a function's
 * boilerplate, once. Included by the files that use them; on its own it assembles to nothing.
 */
#ifndef DK_ARM64_MACROS_S
#define DK_ARM64_MACROS_S

/* LEAF name, "instruction": a global function of that one instruction and a return. */
    .macro LEAF name, instruction
    .global \name
    .type \name, @function
\name:
    \instruction
    ret
    .size \name, . - \name
    .endm

/* PAIRS op, base, offset, step, reg...: "op first, second, [base, #offset]" for each pair of registers in turn, offset
   moving by step each time (a restore in reverse order has a negative step). */
    .macro PAIRS op, base, offset, step, first, second, rest:vararg
    \op \first, \second, [\base, #(\offset)]
    .ifnb \rest
    PAIRS \op, \base, (\offset) + (\step), \step, \rest
    .endif
    .endm

/* WITH op, operand, reg...: "op reg, operand" for each register. */
    .macro WITH op, operand, regs:vararg
    .irp reg, \regs
    \op \reg, \operand
    .endr
    .endm

#endif
