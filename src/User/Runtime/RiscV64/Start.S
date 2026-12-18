/*
 * riscv64 user-program entry, syscall stub, thread stubs and the collector's register save (#30, #42, #43).
 * The kernel enters _start with a0 = the StartInfo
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

/* ulong* dk_current_thread_slot(void) (#42): the address of this thread's dk_current_thread word, by local-exec TLS. */
    .global dk_current_thread_slot
    .type dk_current_thread_slot, @function
dk_current_thread_slot:
    lui a0, %tprel_hi(dk_current_thread)
    add a0, a0, tp, %tprel_add(dk_current_thread)
    addi a0, a0, %tprel_lo(dk_current_thread)
    ret
    .size dk_current_thread_slot, . - dk_current_thread_slot

/* void dk_thread_finish(ulong stack, int* state, int finished) (#42): ends a runtime thread without touching memory
   but *state: closes its stack object (which unmaps its stack and TLS block), stores `finished` in *state with
   release, wakes every waiter there, and exits with 0. Syscall numbers are src/Abi/SyscallNumber.cs's. */
    .global dk_thread_finish
    .type dk_thread_finish, @function
dk_thread_finish:
    mv s1, a1
    mv s2, a2
    li a7, 11                       /* CapClose(stack) */
    ecall
    fence rw, w
    sw s2, 0(s1)
    mv a0, s1
    li a1, 0x7FFFFFFF
    li a7, 51                       /* FutexWake(state, all) */
    ecall
    li a0, 0
    li a7, 3                        /* ThreadExit(0) */
    ecall
    unimp
    .size dk_thread_finish, . - dk_thread_finish

/* void dk_gc_save_registers(ulong* buffer) (#43): stores the callee-saved registers s0-s11, which may hold references
   the collecting thread's callers keep there, for the collector to scan. */
    .global dk_gc_save_registers
    .type dk_gc_save_registers, @function
dk_gc_save_registers:
    sd s0, 0(a0)
    sd s1, 8(a0)
    sd s2, 16(a0)
    sd s3, 24(a0)
    sd s4, 32(a0)
    sd s5, 40(a0)
    sd s6, 48(a0)
    sd s7, 56(a0)
    sd s8, 64(a0)
    sd s9, 72(a0)
    sd s10, 80(a0)
    sd s11, 88(a0)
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
