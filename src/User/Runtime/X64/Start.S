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

    .data
    .balign 8
    .global __security_cookie
    .type __security_cookie, @object
__security_cookie:
    .quad 0
    .size __security_cookie, . - __security_cookie

    .section .note.GNU-stack, "", @progbits
