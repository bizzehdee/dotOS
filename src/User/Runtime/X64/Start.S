/*
 * x64 user-program entry, syscall stub, thread stubs and the collector's register save (#30, #42, #43).
 * The kernel enters _start with rdi = the StartInfo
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

/* ulong* dk_current_thread_slot(void) (#42): the address of this thread's dk_current_thread word, by local-exec TLS
   (the word is in this image's TLS block, at a link-time offset from the thread pointer). */
    .global dk_current_thread_slot
    .type dk_current_thread_slot, @function
dk_current_thread_slot:
    .cfi_startproc
    mov %fs:0, %rax                 /* the control block's self pointer: the thread pointer */
    add $dk_current_thread@tpoff, %rax
    ret
    .cfi_endproc
    .size dk_current_thread_slot, . - dk_current_thread_slot

/* void dk_thread_finish(ulong stack, int* state, int finished) (#42): ends a runtime thread without touching memory
   but *state: closes its stack object (which unmaps its stack and TLS block), stores `finished` in *state, wakes every
   waiter there, and exits with 0. Syscall numbers are src/Abi/SyscallNumber.cs's, which never change. */
    .global dk_thread_finish
    .type dk_thread_finish, @function
dk_thread_finish:
    .cfi_startproc
    mov %rsi, %r12
    mov %edx, %r13d
    mov $11, %eax                   /* CapClose(stack) */
    syscall
    mov %r13d, (%r12)               /* x64 stores are released in order */
    mov %r12, %rdi
    mov $0x7FFFFFFF, %esi
    mov $51, %eax                   /* FutexWake(state, all) */
    syscall
    xor %edi, %edi
    mov $3, %eax                    /* ThreadExit(0) */
    syscall
    ud2
    .cfi_endproc
    .size dk_thread_finish, . - dk_thread_finish

/* void dk_gc_save_registers(ulong* buffer) (#43): stores the callee-saved registers, which may hold references the
   collecting thread's callers keep there, for the collector to scan. */
    .global dk_gc_save_registers
    .type dk_gc_save_registers, @function
dk_gc_save_registers:
    .cfi_startproc
    mov %rbx, 0(%rdi)
    mov %rbp, 8(%rdi)
    mov %r12, 16(%rdi)
    mov %r13, 24(%rdi)
    mov %r14, 32(%rdi)
    mov %r15, 40(%rdi)
    ret
    .cfi_endproc
    .size dk_gc_save_registers, . - dk_gc_save_registers

/* RhpStackProbe (#46): RyuJIT calls it before allocating a frame larger than 0x3000 bytes, with r11 the frame's lowest
   address. It touches every page from the one below rsp down to r11's, in order, so a frame too big for the stack faults
   on the guard page rather than jumping past it. r11 is kept; rsp moves down as it probes and is restored through rbp
   (NativeAOT's contract: dotnet/runtime src/coreclr/runtime/amd64/MiscStubs.S). */
    .global RhpStackProbe
    .type RhpStackProbe, @function
RhpStackProbe:
    .cfi_startproc
    push %rbp
    .cfi_adjust_cfa_offset 8
    .cfi_offset %rbp, -16
    mov %rsp, %rbp
    .cfi_def_cfa_register %rbp
    and $-4096, %rsp
1:  sub $4096, %rsp
    test %eax, (%rsp)
    cmp %r11, %rsp
    jg 1b
    mov %rbp, %rsp
    pop %rbp
    .cfi_def_cfa %rsp, 8
    ret
    .cfi_endproc
    .size RhpStackProbe, . - RhpStackProbe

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
