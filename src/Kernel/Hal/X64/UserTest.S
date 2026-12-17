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
user_read:
    mov (%rdi), %rax
    ud2
dk_user_test_image_end:

    .balign 8
dk_user_test_layout_table:
    .quad dk_user_test_image
    .quad dk_user_test_image_end
    .quad user_loop - dk_user_test_image
    .quad user_read - dk_user_test_image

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
