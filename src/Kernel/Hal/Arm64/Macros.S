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

    .equ HCR_RW,      (1 << 31)             /* EL1 is AArch64 */
    .equ HCR_PAC,     (3 << 40)             /* APK and API: PAC works below EL2. Ignored on a CPU without it */
    .equ SCTLR_EL1_RES1, 0x30d00800         /* the bits that are 1 on a CPU without later features; the MMU off */
    .equ SPSR_EL1H_MASKED, 0x3c5

/* LEAVE_EL2 next: from EL2 without VHE to EL1, at the label next, with EL2 out of the way: no traps, the timer and the GIC's
   registers left to EL1. The MMU is off there. Changes x9 only. Its constants need an .ltorg nearby. */
    .macro LEAVE_EL2 next
    ldr x9, =(HCR_RW | HCR_PAC)
    msr hcr_el2, x9
    mrs x9, cnthctl_el2
    orr x9, x9, #3
    msr cnthctl_el2, x9
    msr cntvoff_el2, xzr
    mov x9, #0x33ff
    msr cptr_el2, x9
    msr hstr_el2, xzr
    mrs x9, mdcr_el2
    bic x9, x9, #0xf00                      /* TDE, TDA, TDOSA and TDRA: debug registers and exceptions are EL1's (#194) */
    msr mdcr_el2, x9
    msr vttbr_el2, xzr
    mrs x9, midr_el1
    msr vpidr_el2, x9
    mrs x9, mpidr_el1
    msr vmpidr_el2, x9
    mrs x9, id_aa64pfr0_el1
    ubfx x9, x9, #24, #4                    /* the GIC's system registers */
    cbz x9, .Lno_gic\@
    mrs x9, S3_4_C12_C9_5                   /* ICC_SRE_EL2: SRE and Enable */
    orr x9, x9, #1
    orr x9, x9, #8
    msr S3_4_C12_C9_5, x9
    isb
    msr S3_4_C12_C11_0, xzr                 /* ICH_HCR_EL2 */
.Lno_gic\@:
    ldr x9, =SCTLR_EL1_RES1
    msr sctlr_el1, x9
    mov x9, #SPSR_EL1H_MASKED
    msr spsr_el2, x9
    adr x9, \next
    msr elr_el2, x9
    isb
    eret
    .endm

/* WRITE_KEY low, high: key A. Only on a CPU with PAC; the caller synchronises. */
    .macro WRITE_KEY low, high
    msr S3_0_C2_C1_0, \low          /* APIAKeyLo_EL1 */
    msr S3_0_C2_C1_1, \high         /* APIAKeyHi_EL1 */
    .endm

#endif
