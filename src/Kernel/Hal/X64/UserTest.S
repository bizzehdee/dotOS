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

    /* reg = rbx + n, and its check: a mismatch jumps to the count of changed registers. */
    .macro SET_FROM_RBX n, reg
    lea \n(%rbx), \reg
    .endm

    .macro SET_FROM_RDI n, reg
    lea \n(%rdi), \reg
    .endm

    /* The loop's check: a mismatch jumps to the count of changed registers. */
    .macro CHECK_LOOP n, reg
    lea \n(%rbx), %rax
    cmp %rax, \reg
    jne 2f
    .endm

    .macro CHECK_FROM_RBX n, reg
    lea \n(%rbx), %rcx
    cmp %rcx, \reg
    jne 3f
    .endm

    .section .rodata.dk_user_test, "a"
    .balign 16
dk_user_test_image:
user_loop:
    mov %rdi, %rbx
    .irp pair, "1,%rbp", "2,%r12", "3,%r13", "4,%r14", "5,%r15"
    SET_FROM_RDI \pair
    .endr
    movq %rbp, %xmm0
    movq %r12, %xmm8
    movq %r13, %xmm15
1:  incq (%rbx)
    mov %fs:0, %rax
    mov %rax, 8(%rbx)
    .irp pair, "1,%rbp", "2,%r12", "3,%r13", "4,%r14", "5,%r15"
    CHECK_LOOP \pair
    .endr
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
   calls Yield and counts any that came back changed in data[0]; then ThreadExit(42). rax, rdx (results) and rcx,
   r11 (taken by syscall) are not checked. The status of each refused call is checked in C# (kernel-tests,
   SyscallStatusTests, #114). */
user_syscalls:
    mov %rdi, %rbx
    .irp pair, "3,%rsi", "5,%r8", "6,%r9", "7,%r10", "8,%r12", "9,%r13", "10,%r14", "11,%r15", "2,%rbp", "4,%rdi"
    SET_FROM_RBX \pair
    .endr
    movq %rbp, %xmm0
    movq %r12, %xmm7
    movq %r15, %xmm15
    mov $4, %eax                     /* Yield */
    syscall
    .irp pair, "3,%rsi", "5,%r8", "6,%r9", "7,%r10", "8,%r12", "9,%r13", "10,%r14", "11,%r15", "2,%rbp", "4,%rdi"
    CHECK_FROM_RBX \pair
    .endr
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
    .quad 0                         /* no signed return addresses here (#105) */
    .quad 0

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
