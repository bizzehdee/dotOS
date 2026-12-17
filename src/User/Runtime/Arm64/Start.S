/*
 * arm64 user-program entry and syscall stub (#30). The kernel enters _start with x0 = the StartInfo
 * (src/Abi/StartInfo.cs), sp 16-byte aligned on the initial stack, and every other register zero.
 */

    .text
    .global _start
    .type _start, @function
_start:
    mov x29, xzr                    /* the outermost frame */
    mov x30, xzr
    ldr x9, [x0, #48]               /* StartInfo.Random: the stack cookie, before any guarded function runs */
    adrp x10, __security_cookie
    str x9, [x10, :lo12:__security_cookie]
    bl dk_user_start
    udf #0
    .size _start, . - _start

/* byte* dk_ready_to_run_header(void): ILC's module header. */
    .global dk_ready_to_run_header
    .type dk_ready_to_run_header, @function
dk_ready_to_run_header:
    adrp x0, __ReadyToRunHeader
    add x0, x0, :lo12:__ReadyToRunHeader
    ret
    .size dk_ready_to_run_header, . - dk_ready_to_run_header

/* Status dk_syscall(ulong number, ulong a0, ulong a1, ulong a2, ulong* value): plan §7's registers. x4 (value)
   comes back unchanged. */
    .global dk_syscall
    .type dk_syscall, @function
dk_syscall:
    mov x8, x0
    mov x0, x1
    mov x1, x2
    mov x2, x3
    svc #0
    cbz x4, 1f
    str x1, [x4]
1:  ret
    .size dk_syscall, . - dk_syscall

/* Status dk_syscall6(ulong* registers): registers[0] is the number, [1..6] the six arguments; result registers 1-6 come
   back in registers[1..6]: the value, then a received message's info and words (#35). x9 survives the call. */
    .global dk_syscall6
    .type dk_syscall6, @function
dk_syscall6:
    mov x9, x0
    ldr x8, [x9]
    ldp x0, x1, [x9, #8]
    ldp x2, x3, [x9, #24]
    ldp x4, x5, [x9, #40]
    svc #0
    stp x1, x2, [x9, #8]            /* the value (an IPC's badge), then a message's info and words (#35) */
    stp x3, x4, [x9, #24]
    stp x5, x6, [x9, #40]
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
