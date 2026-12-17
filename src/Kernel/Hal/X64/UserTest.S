/*
 * User-mode test code for the user-threads and user-kernel-isolation scenarios (#29). The kernel copies the bytes
 * between dk_user_test_image and its end into a user page, so the code is position-independent and refers to
 * nothing outside itself.
 *
 * loop (rdi = the thread's data page): fills rbx, rbp, r12-r15 and xmm0, xmm8, xmm15 with values derived from
 * rdi, then forever: counts in data[0], stores what %fs:0 holds (the TLS block's self pointer) in data[8], and
 * counts any register that changed in data[16].
 * read (rdi = an address): loads from it, which must fault when the address is the kernel's.
 */

    .section .rodata.dk_user_test, "a"
    .balign 16
dk_user_test_image:
user_loop:
    mov %rdi, %rbx
    lea 1(%rdi), %rbp
    lea 2(%rdi), %r12
    lea 3(%rdi), %r13
    lea 4(%rdi), %r14
    lea 5(%rdi), %r15
    movq %rbp, %xmm0
    movq %r12, %xmm8
    movq %r13, %xmm15
1:  incq (%rbx)
    mov %fs:0, %rax
    mov %rax, 8(%rbx)
    lea 1(%rbx), %rax
    cmp %rax, %rbp
    jne 2f
    lea 2(%rbx), %rax
    cmp %rax, %r12
    jne 2f
    lea 3(%rbx), %rax
    cmp %rax, %r13
    jne 2f
    lea 4(%rbx), %rax
    cmp %rax, %r14
    jne 2f
    lea 5(%rbx), %rax
    cmp %rax, %r15
    jne 2f
    movq %xmm0, %rax
    cmp %rax, %rbp
    jne 2f
    movq %xmm8, %rax
    cmp %rax, %r12
    jne 2f
    movq %xmm15, %rax
    cmp %rax, %r13
    jne 2f
    jmp 1b
2:  incq 16(%rbx)
    jmp 1b
/* syscalls (rdi = the data page, #28): fills every register the syscall ABI keeps with a value derived from rdi,
   calls Yield and counts any that came back changed in data[0]; then makes each status call and stores its status
   in data[1..8]; then ThreadExit(42). rax, rdx (results) and rcx, r11 (taken by syscall) are not checked. */
user_syscalls:
    mov %rdi, %rbx
    lea 3(%rbx), %rsi
    lea 5(%rbx), %r8
    lea 6(%rbx), %r9
    lea 7(%rbx), %r10
    lea 8(%rbx), %r12
    lea 9(%rbx), %r13
    lea 10(%rbx), %r14
    lea 11(%rbx), %r15
    lea 2(%rbx), %rbp
    lea 4(%rbx), %rdi
    movq %rbp, %xmm0
    movq %r12, %xmm7
    movq %r15, %xmm15
    mov $4, %eax                     /* Yield */
    syscall
    lea 3(%rbx), %rcx
    cmp %rcx, %rsi
    jne 3f
    lea 5(%rbx), %rcx
    cmp %rcx, %r8
    jne 3f
    lea 6(%rbx), %rcx
    cmp %rcx, %r9
    jne 3f
    lea 7(%rbx), %rcx
    cmp %rcx, %r10
    jne 3f
    lea 8(%rbx), %rcx
    cmp %rcx, %r12
    jne 3f
    lea 9(%rbx), %rcx
    cmp %rcx, %r13
    jne 3f
    lea 10(%rbx), %rcx
    cmp %rcx, %r14
    jne 3f
    lea 11(%rbx), %rcx
    cmp %rcx, %r15
    jne 3f
    lea 2(%rbx), %rcx
    cmp %rcx, %rbp
    jne 3f
    lea 4(%rbx), %rcx
    cmp %rcx, %rdi
    jne 3f
    movq %xmm0, %rcx
    cmp %rcx, %rbp
    jne 3f
    movq %xmm7, %rcx
    cmp %rcx, %r12
    jne 3f
    movq %xmm15, %rcx
    cmp %rcx, %r15
    jne 3f
    jmp 4f
3:  incq (%rbx)
4:
    mov $1, %eax                     /* DebugPrint(text, length) */
    lea 0x100(%rbx), %rdi
    mov 0xF8(%rbx), %rsi
    syscall
    mov %rax, 8(%rbx)
    mov $9, %eax                     /* no such call */
    syscall
    mov %rax, 16(%rbx)
    movabs $0x8000000000000000, %rax /* far beyond the table */
    syscall
    mov %rax, 24(%rbx)
    mov $34, %eax                    /* MemClone: reserved, not implemented */
    syscall
    mov %rax, 32(%rbx)
    mov $1, %eax                     /* DebugPrint(a kernel address) */
    mov 0xF0(%rbx), %rdi
    mov $8, %esi
    syscall
    mov %rax, 40(%rbx)
    mov $1, %eax                     /* DebugPrint(null) */
    xor %edi, %edi
    mov $8, %esi
    syscall
    mov %rax, 48(%rbx)
    mov $1, %eax                     /* DebugPrint(an unmapped user address) */
    mov $0x10000000, %edi
    mov $8, %esi
    syscall
    mov %rax, 56(%rbx)
    mov $1, %eax                     /* DebugPrint(too long) */
    lea 0x100(%rbx), %rdi
    mov $1000, %esi
    syscall
    mov %rax, 64(%rbx)
    mov $3, %eax                     /* ThreadExit(42) */
    mov $42, %edi
    syscall
    ud2
user_read:
    mov (%rdi), %rax
    ud2
/* Faults (#31), one each: a write to the code itself, a jump to the data page (first argument: not executable),
   an invalid instruction, a privileged one, a breakpoint, and a stack overflow into the unmapped page below the
   stack. user_read covers reads of unmapped and kernel addresses. */
user_fault_write_code:
    lea user_fault_write_code(%rip), %rax
    movb $0, (%rax)
    ud2
user_fault_execute:
    jmp *%rdi
user_fault_invalid:
    ud2
user_fault_privileged:
    hlt
user_fault_breakpoint:
    int3
    ud2
user_fault_stack:
1:  push %rax
    jmp 1b
dk_user_test_image_end:

    .balign 8
dk_user_test_layout_table:
    .quad dk_user_test_image
    .quad dk_user_test_image_end
    .quad user_loop - dk_user_test_image
    .quad user_read - dk_user_test_image
    .quad user_syscalls - dk_user_test_image
    .quad user_fault_write_code - dk_user_test_image
    .quad user_fault_execute - dk_user_test_image
    .quad user_fault_invalid - dk_user_test_image
    .quad user_fault_privileged - dk_user_test_image
    .quad user_fault_breakpoint - dk_user_test_image
    .quad user_fault_stack - dk_user_test_image

    .text
/* UserTestLayout* dk_user_test_layout(void) */
    .global dk_user_test_layout
    .type dk_user_test_layout, @function
dk_user_test_layout:
    .cfi_startproc
    lea dk_user_test_layout_table(%rip), %rax
    ret
    .cfi_endproc
    .size dk_user_test_layout, . - dk_user_test_layout
