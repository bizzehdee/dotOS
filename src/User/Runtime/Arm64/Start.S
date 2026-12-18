/*
 * arm64 user-program entry, syscall stub, thread stubs and the collector's register save (#30, #42, #43).
 * The kernel enters _start with x0 = the StartInfo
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

/* ulong* dk_current_thread_slot(void) (#42): the address of this thread's dk_current_thread word, by local-exec TLS. */
    .global dk_current_thread_slot
    .type dk_current_thread_slot, @function
dk_current_thread_slot:
    mrs x0, tpidr_el0
    add x0, x0, #:tprel_hi12:dk_current_thread, lsl #12
    add x0, x0, #:tprel_lo12_nc:dk_current_thread
    ret
    .size dk_current_thread_slot, . - dk_current_thread_slot

/* void dk_thread_finish(ulong stack, int* state, int finished) (#42): ends a runtime thread without touching memory
   but *state: closes its stack object (which unmaps its stack and TLS block), stores `finished` in *state with
   release, wakes every waiter there, and exits with 0. Syscall numbers are src/Abi/SyscallNumber.cs's. */
    .global dk_thread_finish
    .type dk_thread_finish, @function
dk_thread_finish:
    mov x19, x1
    mov w20, w2
    mov x8, #11                     /* CapClose(stack) */
    svc #0
    stlr w20, [x19]
    mov x0, x19
    mov x1, #0x7FFFFFFF
    mov x8, #51                     /* FutexWake(state, all) */
    svc #0
    mov x0, xzr
    mov x8, #3                      /* ThreadExit(0) */
    svc #0
    udf #0
    .size dk_thread_finish, . - dk_thread_finish

/* void dk_gc_save_registers(ulong* buffer) (#43): stores the callee-saved registers x19-x29, which may hold references
   the collecting thread's callers keep there, for the collector to scan. */
    .global dk_gc_save_registers
    .type dk_gc_save_registers, @function
dk_gc_save_registers:
    stp x19, x20, [x0]
    stp x21, x22, [x0, #16]
    stp x23, x24, [x0, #32]
    stp x25, x26, [x0, #48]
    stp x27, x28, [x0, #64]
    str x29, [x0, #80]
    ret
    .size dk_gc_save_registers, . - dk_gc_save_registers

    .section .tbss, "awT", @nobits
    .balign 8
    .type dk_current_thread, @object
dk_current_thread:
    .zero 8
    .size dk_current_thread, . - dk_current_thread

    .data
    .balign 8
    .global __security_cookie
    .type __security_cookie, @object
__security_cookie:
    .quad 0
    .size __security_cookie, . - __security_cookie

    .section .note.GNU-stack, "", @progbits
