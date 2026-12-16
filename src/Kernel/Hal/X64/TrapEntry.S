/*
 * x64 exception entry for vectors 0-31. Each stub makes the stack look the same: a 0 where the CPU
 * pushes no error code, then the vector. The common path saves the general registers and CR2 to
 * complete an X64TrapFrame and calls dk_trap_dispatch(frame). Every M1 trap is fatal, so nothing
 * returns; resumable traps arrive with M4.
 */

    .text

    .macro TRAP_STUB vector, error_code
    .type dk_x64_trap_stub_\vector, @function
dk_x64_trap_stub_\vector:
    .if \error_code == 0
    pushq $0
    .endif
    pushq $\vector
    jmp dk_x64_trap_common
    .size dk_x64_trap_stub_\vector, . - dk_x64_trap_stub_\vector
    .endm

    /* The CPU pushes an error code for 8, 10-14, 17, 21, 29 and 30 (Intel SDM Vol. 3A, 6.13). */
    TRAP_STUB 0, 0
    TRAP_STUB 1, 0
    TRAP_STUB 2, 0
    TRAP_STUB 3, 0
    TRAP_STUB 4, 0
    TRAP_STUB 5, 0
    TRAP_STUB 6, 0
    TRAP_STUB 7, 0
    TRAP_STUB 8, 1
    TRAP_STUB 9, 0
    TRAP_STUB 10, 1
    TRAP_STUB 11, 1
    TRAP_STUB 12, 1
    TRAP_STUB 13, 1
    TRAP_STUB 14, 1
    TRAP_STUB 15, 0
    TRAP_STUB 16, 0
    TRAP_STUB 17, 1
    TRAP_STUB 18, 0
    TRAP_STUB 19, 0
    TRAP_STUB 20, 0
    TRAP_STUB 21, 1
    TRAP_STUB 22, 0
    TRAP_STUB 23, 0
    TRAP_STUB 24, 0
    TRAP_STUB 25, 0
    TRAP_STUB 26, 0
    TRAP_STUB 27, 0
    TRAP_STUB 28, 0
    TRAP_STUB 29, 1
    TRAP_STUB 30, 1
    TRAP_STUB 31, 0

    /* Pushed in reverse order of X64TrapFrame's fields, so the frame starts at the final rsp. */
    .type dk_x64_trap_common, @function
dk_x64_trap_common:
    push %rax
    push %rbx
    push %rcx
    push %rdx
    push %rsi
    push %rdi
    push %rbp
    push %r8
    push %r9
    push %r10
    push %r11
    push %r12
    push %r13
    push %r14
    push %r15
    mov %cr2, %rax
    push %rax
    mov %rsp, %rdi                  /* X64TrapFrame* */
    cld                             /* the System V ABI requires DF clear at a call */
    and $-16, %rsp
    call dk_trap_dispatch
1:  cli
    hlt
    jmp 1b
    .size dk_x64_trap_common, . - dk_x64_trap_common

    .section .rodata
    .balign 8
    .global dk_x64_trap_stubs
dk_x64_trap_stubs:
    .irp vector, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31
    .quad dk_x64_trap_stub_\vector
    .endr
