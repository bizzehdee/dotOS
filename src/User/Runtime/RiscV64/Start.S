/*
 * riscv64 user-program entry and syscall stub (#30). The kernel enters _start with a0 = the StartInfo
 * (src/Abi/StartInfo.cs), sp 16-byte aligned on the initial stack, tp the TLS register, and every other register
 * zero. gp is never used: the image links without relaxation.
 */

    .text
    .global _start
    .type _start, @function
_start:
    li s0, 0                        /* the outermost frame */
    ld t0, 48(a0)                   /* StartInfo.Random: the stack cookie, before any guarded function runs */
    lla t1, __security_cookie
    sd t0, 0(t1)
    call dk_user_start
    unimp
    .size _start, . - _start

/* byte* dk_ready_to_run_header(void): ILC's module header. */
    .global dk_ready_to_run_header
    .type dk_ready_to_run_header, @function
dk_ready_to_run_header:
    lla a0, __ReadyToRunHeader
    ret
    .size dk_ready_to_run_header, . - dk_ready_to_run_header

/* Status dk_syscall(ulong number, ulong a0, ulong a1, ulong a2, ulong* value): plan §7's registers. a4 (value)
   comes back unchanged. */
    .global dk_syscall
    .type dk_syscall, @function
dk_syscall:
    mv a7, a0
    mv a0, a1
    mv a1, a2
    mv a2, a3
    ecall
    beqz a4, 1f
    sd a1, 0(a4)
1:  ret
    .size dk_syscall, . - dk_syscall

    .data
    .balign 8
    .global __security_cookie
    .type __security_cookie, @object
__security_cookie:
    .quad 0
    .size __security_cookie, . - __security_cookie

    .section .note.GNU-stack, "", @progbits
