/*
 * x64 user-program entry and syscall stub (#30). The kernel enters _start with rdi = the StartInfo
 * (src/Abi/StartInfo.cs), rsp 16-byte aligned on the initial stack, and every other register zero.
 */

    .text
    .global _start
    .type _start, @function
_start:
    .cfi_startproc
    .cfi_undefined %rip             /* the outermost frame */
    xor %ebp, %ebp
    and $-16, %rsp
    mov 48(%rdi), %rax              /* StartInfo.Random: the stack cookie, before any guarded function runs */
    mov %rax, __security_cookie(%rip)
    call dk_user_start
    ud2
    .cfi_endproc
    .size _start, . - _start

/* byte* dk_ready_to_run_header(void): ILC's module header. */
    .global dk_ready_to_run_header
    .type dk_ready_to_run_header, @function
dk_ready_to_run_header:
    .cfi_startproc
    lea __ReadyToRunHeader(%rip), %rax
    ret
    .cfi_endproc
    .size dk_ready_to_run_header, . - dk_ready_to_run_header

/* Status dk_syscall(ulong number, ulong a0, ulong a1, ulong a2, ulong* value): plan §7's registers; syscall takes
   rcx and r11. r8 (value) comes back unchanged. */
    .global dk_syscall
    .type dk_syscall, @function
dk_syscall:
    .cfi_startproc
    mov %rdi, %rax
    mov %rsi, %rdi
    mov %rdx, %rsi
    mov %rcx, %rdx
    syscall
    test %r8, %r8
    jz 1f
    mov %rdx, (%r8)
1:  ret
    .cfi_endproc
    .size dk_syscall, . - dk_syscall

/* Status dk_syscall6(ulong* registers): registers[0] is the number, [1..6] the six arguments; result registers 1-6 come
   back in registers[1..6]: the value, then a received message's info and words (#35). For calls that use every
   argument register (#32) or return a message. */
    .global dk_syscall6
    .type dk_syscall6, @function
dk_syscall6:
    .cfi_startproc
    push %rbx
    .cfi_adjust_cfa_offset 8
    mov %rdi, %rbx
    mov (%rbx), %rax
    mov 8(%rbx), %rdi
    mov 16(%rbx), %rsi
    mov 24(%rbx), %rdx
    mov 32(%rbx), %r10
    mov 40(%rbx), %r8
    mov 48(%rbx), %r9
    syscall
    mov %rdx, 8(%rbx)               /* the value (an IPC's badge), then a message's info and words (#35) */
    mov %rdi, 16(%rbx)
    mov %rsi, 24(%rbx)
    mov %r10, 32(%rbx)
    mov %r8, 40(%rbx)
    mov %r9, 48(%rbx)
    pop %rbx
    .cfi_adjust_cfa_offset -8
    ret
    .cfi_endproc
    .size dk_syscall6, . - dk_syscall6

    .data
    .balign 8
    .global __security_cookie
    .type __security_cookie, @object
__security_cookie:
    .quad 0
    .size __security_cookie, . - __security_cookie

    .section .note.GNU-stack, "", @progbits
