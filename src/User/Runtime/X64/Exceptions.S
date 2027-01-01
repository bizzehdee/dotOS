/*
 * x64: throwing, and calling the handlers of a method with its registers (#120). FrameRegisters
 * (Exceptions/FrameRegisters.cs): the address to go on at, then the registers by their DWARF numbers
 * (rbx 3, rbp 6, rsp 7, r12 to r15).
 */

    .equ FRAME_BYTES, 8 * 97
    .equ PC, 0
    .equ RBX, 8 + 8 * 3
    .equ RBP, 8 + 8 * 6
    .equ RSP, 8 + 8 * 7
    .equ R12, 8 + 8 * 12
    .equ R13, 8 + 8 * 13
    .equ R14, 8 + 8 * 14
    .equ R15, 8 + 8 * 15

    .macro LOAD_KEPT from
    mov RBX(\from), %rbx
    mov RBP(\from), %rbp
    mov R12(\from), %r12
    mov R13(\from), %r13
    mov R14(\from), %r14
    mov R15(\from), %r15
    .endm

    .text

/* void RhpThrowEx(object exception): what ILC calls for `throw`. Does not return. */
    .global RhpThrowEx
    .type RhpThrowEx, @function
RhpThrowEx:
    .cfi_startproc
    xor %edx, %edx
    jmp 1f
    .cfi_endproc
    .size RhpThrowEx, . - RhpThrowEx

/* void RhpRethrow(void): `throw;`. */
    .global RhpRethrow
    .type RhpRethrow, @function
RhpRethrow:
    .cfi_startproc
    xor %edi, %edi
    mov $1, %edx
1:  mov (%rsp), %rax
    lea 8(%rsp), %rcx
    sub $(FRAME_BYTES + 8 + 8), %rsp    /* with the return address a multiple of 16 */
    .cfi_adjust_cfa_offset FRAME_BYTES + 16
    mov %rax, PC(%rsp)
    mov %rcx, RSP(%rsp)
    mov %rbx, RBX(%rsp)
    mov %rbp, RBP(%rsp)
    mov %r12, R12(%rsp)
    mov %r13, R13(%rsp)
    mov %r14, R14(%rsp)
    mov %r15, R15(%rsp)
    mov %rsp, %rsi
    call dk_dispatch
    ud2
    .cfi_endproc
    .size RhpRethrow, . - RhpRethrow

/* ulong dk_call_handler(ulong handler, FrameRegisters* frame, nint exception): runs a catch, finally or filter in the
   frame of its method, and gives what it returns. An exception out of it is stopped at dk_handler_returned. */
    .global dk_call_handler
    .type dk_call_handler, @function
dk_call_handler:
    .cfi_startproc
    push %rbx
    .cfi_adjust_cfa_offset 8
    .cfi_offset %rbx, -16
    push %rbp
    .cfi_adjust_cfa_offset 8
    .cfi_offset %rbp, -24
    push %r12
    .cfi_adjust_cfa_offset 8
    .cfi_offset %r12, -32
    push %r13
    .cfi_adjust_cfa_offset 8
    .cfi_offset %r13, -40
    push %r14
    .cfi_adjust_cfa_offset 8
    .cfi_offset %r14, -48
    push %r15
    .cfi_adjust_cfa_offset 8
    .cfi_offset %r15, -56
    sub $8, %rsp
    .cfi_adjust_cfa_offset 8
    mov %rdi, %rax
    LOAD_KEPT %rsi
    mov %rdx, %rdi
    call *%rax
dk_handler_returned:
    add $8, %rsp
    .cfi_adjust_cfa_offset -8
    pop %r15
    .cfi_adjust_cfa_offset -8
    pop %r14
    .cfi_adjust_cfa_offset -8
    pop %r13
    .cfi_adjust_cfa_offset -8
    pop %r12
    .cfi_adjust_cfa_offset -8
    pop %rbp
    .cfi_adjust_cfa_offset -8
    pop %rbx
    .cfi_adjust_cfa_offset -8
    ret
    .cfi_endproc
    .size dk_call_handler, . - dk_call_handler

/* ulong dk_handler_return(void): where a handler returns to. */
    .global dk_handler_return
    .type dk_handler_return, @function
dk_handler_return:
    .cfi_startproc
    lea dk_handler_returned(%rip), %rax
    ret
    .cfi_endproc
    .size dk_handler_return, . - dk_handler_return

/* void dk_resume(FrameRegisters* frame): goes on in that frame, at its address, with 0 as the result of the call it
   was in. What is below its stack pointer is gone. */
    .global dk_resume
    .type dk_resume, @function
dk_resume:
    .cfi_startproc
    LOAD_KEPT %rdi
    mov PC(%rdi), %rcx
    mov RSP(%rdi), %rsp
    xor %eax, %eax
    jmp *%rcx
    .cfi_endproc
    .size dk_resume, . - dk_resume

/* ulong dk_authenticate(ulong returnAddress, ulong stackPointer): arm64 alone signs return addresses. */
    .global dk_authenticate
    .type dk_authenticate, @function
dk_authenticate:
    .cfi_startproc
    mov %rdi, %rax
    ret
    .cfi_endproc
    .size dk_authenticate, . - dk_authenticate

    .section .note.GNU-stack, "", @progbits
