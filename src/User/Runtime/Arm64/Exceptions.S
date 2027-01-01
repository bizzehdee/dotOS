/*
 * arm64: throwing, and calling the handlers of a method with its registers (#120). FrameRegisters
 * (Exceptions/FrameRegisters.cs): the address to go on at, then the registers by their DWARF numbers
 * (x0 to x30 from 0, sp 31, d0 to d31 from 64).
 */

    .equ FRAME_BYTES, 8 * 98                /* 97 words, and one to make it a multiple of 16 */
    .equ X19, 8 + 8 * 19
    .equ X21, 8 + 8 * 21
    .equ X23, 8 + 8 * 23
    .equ X25, 8 + 8 * 25
    .equ X27, 8 + 8 * 27
    .equ X29, 8 + 8 * 29
    .equ X31, 8 + 8 * 31
    .equ D8, 8 + 8 * (64 + 8)

    .macro LOAD_KEPT from
    ldp x19, x20, [\from, #X19]
    ldp x21, x22, [\from, #X21]
    ldp x23, x24, [\from, #X23]
    ldp x25, x26, [\from, #X25]
    ldp x27, x28, [\from, #X27]
    ldr x29, [\from, #X29]
    add x9, \from, #D8
    ldp d8, d9, [x9]
    ldp d10, d11, [x9, #16]
    ldp d12, d13, [x9, #32]
    ldp d14, d15, [x9, #48]
    .endm

    .text

/* void RhpThrowEx(object exception): what ILC calls for `throw`. Does not return. */
    .global RhpThrowEx
    .type RhpThrowEx, @function
RhpThrowEx:
    mov w2, #0
    b 1f
    .size RhpThrowEx, . - RhpThrowEx

/* void RhpRethrow(void): `throw;`. */
    .global RhpRethrow
    .type RhpRethrow, @function
RhpRethrow:
    mov x0, #0
    mov w2, #1
1:  mov x10, sp
    sub sp, sp, #FRAME_BYTES
    str x30, [sp]
    stp x19, x20, [sp, #X19]
    stp x21, x22, [sp, #X21]
    stp x23, x24, [sp, #X23]
    stp x25, x26, [sp, #X25]
    stp x27, x28, [sp, #X27]
    stp x29, x30, [sp, #X29]
    str x10, [sp, #X31]
    add x9, sp, #D8
    stp d8, d9, [x9]
    stp d10, d11, [x9, #16]
    stp d12, d13, [x9, #32]
    stp d14, d15, [x9, #48]
    mov x1, sp
    bl dk_dispatch
    udf #0
    .size RhpRethrow, . - RhpRethrow

/* ulong dk_call_handler(ulong handler, FrameRegisters* frame, nint exception): runs a catch, finally or filter in the
   frame of its method, and gives what it returns. An exception out of it is stopped at dk_handler_returned. */
    .global dk_call_handler
    .type dk_call_handler, @function
dk_call_handler:
    hint #25                        /* paciasp: signs x30 where the CPU can */
    stp x29, x30, [sp, #-160]!
    stp x19, x20, [sp, #16]
    stp x21, x22, [sp, #32]
    stp x23, x24, [sp, #48]
    stp x25, x26, [sp, #64]
    stp x27, x28, [sp, #80]
    stp d8, d9, [sp, #96]
    stp d10, d11, [sp, #112]
    stp d12, d13, [sp, #128]
    stp d14, d15, [sp, #144]
    mov x8, x0
    LOAD_KEPT x1
    mov x0, x2
    blr x8
dk_handler_returned:
    ldp d14, d15, [sp, #144]
    ldp d12, d13, [sp, #128]
    ldp d10, d11, [sp, #112]
    ldp d8, d9, [sp, #96]
    ldp x27, x28, [sp, #80]
    ldp x25, x26, [sp, #64]
    ldp x23, x24, [sp, #48]
    ldp x21, x22, [sp, #32]
    ldp x19, x20, [sp, #16]
    ldp x29, x30, [sp], #160
    hint #29                        /* autiasp */
    ret
    .size dk_call_handler, . - dk_call_handler

/* ulong dk_handler_return(void): where a handler returns to. */
    .global dk_handler_return
    .type dk_handler_return, @function
dk_handler_return:
    adrp x0, dk_handler_returned
    add x0, x0, :lo12:dk_handler_returned
    ret
    .size dk_handler_return, . - dk_handler_return

/* void dk_resume(FrameRegisters* frame): goes on in that frame, at its address, with 0 as the result of the call it
   was in. What is below its stack pointer is gone. */
    .global dk_resume
    .type dk_resume, @function
dk_resume:
    LOAD_KEPT x0
    ldr x30, [x0]
    ldr x10, [x0, #X31]
    mov sp, x10
    mov x0, #0
    ret
    .size dk_resume, . - dk_resume

/* ulong dk_authenticate(ulong returnAddress, ulong stackPointer): the address without its signature, or one that
   nothing is at when that is wrong (autia1716). Does nothing on a CPU that does not sign. */
    .global dk_authenticate
    .type dk_authenticate, @function
dk_authenticate:
    mov x17, x0
    mov x16, x1
    hint #12
    mov x0, x17
    ret
    .size dk_authenticate, . - dk_authenticate

    .section .note.GNU-stack, "", @progbits
