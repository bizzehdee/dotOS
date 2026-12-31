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

/* Return addresses signed with key A and the stack pointer (PAC, #105), as the compiler's code has it: SIGN before the frame is
   made, CHECK once it is gone. Hints, which do nothing on a CPU without PAC or while it is off. */
    .macro SIGN_RETURN
    hint #25                        /* paciasp */
    .endm

    .macro CHECK_RETURN
    hint #29                        /* autiasp */
    .endm

    .equ SCTLR_SIGN_WITH_A, (1 << 31)       /* EnIA */

/* WRITE_KEY low, high: key A. Only on a CPU with PAC; the caller synchronises. */
    .macro WRITE_KEY low, high
    msr S3_0_C2_C1_0, \low          /* APIAKeyLo_EL1 */
    msr S3_0_C2_C1_1, \high         /* APIAKeyHi_EL1 */
    .endm

#endif
