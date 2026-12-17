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

/* Status dk_syscall6(ulong* registers): registers[0] is the number, [1..6] the six arguments; result registers 1-6 come
   back in registers[1..6]: the value, then a received message's info and words (#35). t0 survives the call. */
    .global dk_syscall6
    .type dk_syscall6, @function
dk_syscall6:
    mv t0, a0
    ld a7, 0(t0)
    ld a0, 8(t0)
    ld a1, 16(t0)
    ld a2, 24(t0)
    ld a3, 32(t0)
    ld a4, 40(t0)
    ld a5, 48(t0)
    ecall
    sd a1, 8(t0)                    /* the value (an IPC's badge), then a message's info and words (#35) */
    sd a2, 16(t0)
    sd a3, 24(t0)
    sd a4, 32(t0)
    sd a5, 40(t0)
    sd a6, 48(t0)
    ret
    .size dk_syscall6, . - dk_syscall6

    .data
    .balign 8
    .global __security_cookie
    .type __security_cookie, @object
__security_cookie:
    .quad 0
    .size __security_cookie, . - __security_cookie

    .section .note.GNU-stack, "", @progbits
