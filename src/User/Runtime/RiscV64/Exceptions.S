/*
 * riscv64: throwing, and calling the handlers of a method with its registers (#120). FrameRegisters
 * (Exceptions/FrameRegisters.cs): the address to go on at, then the registers by their DWARF numbers
 * (x0 to x31 from 0, f0 to f31 from 32).
 */

    .equ FRAME_BYTES, 8 * 98                /* 97 words, and one to make it a multiple of 16 */

    .macro X op, register, number, base
    \op \register, (8 + 8 * \number)(\base)
    .endm

    .macro F op, register, number, base
    \op \register, (8 + 8 * (32 + \number))(\base)
    .endm

    .macro KEPT opx, opf, base
    X \opx, s0, 8, \base
    X \opx, s1, 9, \base
    X \opx, s2, 18, \base
    X \opx, s3, 19, \base
    X \opx, s4, 20, \base
    X \opx, s5, 21, \base
    X \opx, s6, 22, \base
    X \opx, s7, 23, \base
    X \opx, s8, 24, \base
    X \opx, s9, 25, \base
    X \opx, s10, 26, \base
    X \opx, s11, 27, \base
    F \opf, fs0, 8, \base
    F \opf, fs1, 9, \base
    F \opf, fs2, 18, \base
    F \opf, fs3, 19, \base
    F \opf, fs4, 20, \base
    F \opf, fs5, 21, \base
    F \opf, fs6, 22, \base
    F \opf, fs7, 23, \base
    F \opf, fs8, 24, \base
    F \opf, fs9, 25, \base
    F \opf, fs10, 26, \base
    F \opf, fs11, 27, \base
    .endm

    .text

/* void RhpThrowEx(object exception): what ILC calls for `throw`. Does not return. */
    .global RhpThrowEx
    .type RhpThrowEx, @function
RhpThrowEx:
    li a2, 0
    j 1f
    .size RhpThrowEx, . - RhpThrowEx

/* void RhpRethrow(void): `throw;`. */
    .global RhpRethrow
    .type RhpRethrow, @function
RhpRethrow:
    li a0, 0
    li a2, 1
1:  mv t0, sp
    addi sp, sp, -FRAME_BYTES
    sd ra, 0(sp)
    X sd, ra, 1, sp
    X sd, t0, 2, sp
    KEPT sd, fsd, sp
    mv a1, sp
    call dk_dispatch
    unimp
    .size RhpRethrow, . - RhpRethrow

/* ulong dk_call_handler(ulong handler, FrameRegisters* frame, nint exception): runs a catch, finally or filter in the
   frame of its method, and gives what it returns. An exception out of it is stopped at dk_handler_returned. */
    .global dk_call_handler
    .type dk_call_handler, @function
dk_call_handler:
    addi sp, sp, -FRAME_BYTES
    X sd, ra, 1, sp
    KEPT sd, fsd, sp
    mv t0, a0
    KEPT ld, fld, a1
    mv a0, a2
    jalr t0
dk_handler_returned:
    X ld, ra, 1, sp
    KEPT ld, fld, sp
    addi sp, sp, FRAME_BYTES
    ret
    .size dk_call_handler, . - dk_call_handler

/* ulong dk_handler_return(void): where a handler returns to. */
    .global dk_handler_return
    .type dk_handler_return, @function
dk_handler_return:
    lla a0, dk_handler_returned
    ret
    .size dk_handler_return, . - dk_handler_return

/* void dk_resume(FrameRegisters* frame): goes on in that frame, at its address, with 0 as the result of the call it
   was in. What is below its stack pointer is gone. */
    .global dk_resume
    .type dk_resume, @function
dk_resume:
    KEPT ld, fld, a0
    ld t0, 0(a0)
    X ld, sp, 2, a0
    li a0, 0
    jr t0
    .size dk_resume, . - dk_resume

/* ulong dk_authenticate(ulong returnAddress, ulong stackPointer): arm64 alone signs return addresses. */
    .global dk_authenticate
    .type dk_authenticate, @function
dk_authenticate:
    ret
    .size dk_authenticate, . - dk_authenticate

    .section .note.GNU-stack, "", @progbits
