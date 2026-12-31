/*
 * User-mode test code for the user-threads and user-kernel-isolation scenarios (#29). The kernel copies the bytes
 * between dk_user_test_image and its end into a user page, so the code is position-independent and refers to
 * nothing outside itself (no relaxation, so the linker leaves the branches as written).
 *
 * loop (a0 = the thread's data page): fills s0-s3, s11, fs0, ft0 and fa7 with values derived from a0, then
 * forever: counts in data[0], stores tp in data[8], and counts any register that changed in data[16].
 * read (a0 = an address): loads from it, which must fault when the address is the kernel's.
 */

    .option push
    .option norelax
    .section .rodata.dk_user_test, "a"
    .balign 16
dk_user_test_image:
user_loop:
    mv s0, a0
    addi s1, a0, 1
    addi s2, a0, 2
    addi s3, a0, 3
    addi s11, a0, 4
    fmv.d.x fs0, s1
    fmv.d.x ft0, s2
    fmv.d.x fa7, s3
1:  ld t0, 0(s0)
    addi t0, t0, 1
    sd t0, 0(s0)
    sd tp, 8(s0)
    addi t0, s0, 1
    bne t0, s1, 2f
    addi t0, s0, 2
    bne t0, s2, 2f
    addi t0, s0, 3
    bne t0, s3, 2f
    addi t0, s0, 4
    bne t0, s11, 2f
    fmv.x.d t0, fs0
    bne t0, s1, 2f
    fmv.x.d t0, ft0
    bne t0, s2, 2f
    fmv.x.d t0, fa7
    bne t0, s3, 2f
    j 1b
2:  ld t0, 16(s0)
    addi t0, t0, 1
    sd t0, 16(s0)
    j 1b
/* syscalls (a0 = the data page, #28): fills every register the syscall ABI keeps with a value derived from a0,
   calls Yield and counts any that came back changed in data[0]; then ThreadExit(42). a0 and a1 (results) are not
   checked; t6 is the scratch register. The status of each refused call is checked in C# (kernel-tests,
   SyscallStatusTests, #114). */
user_syscalls:
    mv s0, a0
    .irp n, 1,3,5,6,7,9,12,13,14,15,16,18,19,20,21,22,23,24,25,26,27,28,29,30
    addi x\n, s0, \n
    .endr
    fmv.d.x fs0, s1
    fmv.d.x ft0, s2
    fmv.d.x fa7, s3
    li a7, 4                         /* Yield */
    ecall
    .irp n, 1,3,5,6,7,9,12,13,14,15,16,18,19,20,21,22,23,24,25,26,27,28,29,30
    addi t6, s0, \n
    bne t6, x\n, 3f
    .endr
    fmv.x.d t6, fs0
    bne t6, s1, 3f
    fmv.x.d t6, ft0
    bne t6, s2, 3f
    fmv.x.d t6, fa7
    bne t6, s3, 3f
    li t6, 4
    bne t6, a7, 3f
    j 4f
3:  ld t6, 0(s0)
    addi t6, t6, 1
    sd t6, 0(s0)
4:
    li a7, 3                         /* ThreadExit(42) */
    li a0, 42
    ecall
    unimp
user_read:
    ld t0, 0(a0)
    unimp
/* Faults (#31), one each: a write to the code itself, a jump to the data page (first argument: not executable),
   an invalid instruction, a privileged one, a breakpoint, and a stack overflow into the unmapped page below the
   stack. user_read covers reads of unmapped and kernel addresses. */
user_fault_write_code:
    auipc t0, 0
    sb zero, 0(t0)
    unimp
user_fault_execute:
    jr a0
user_fault_invalid:
    unimp
user_fault_privileged:
    csrr a0, sstatus
    unimp
user_fault_breakpoint:
    ebreak
user_fault_stack:
1:  addi sp, sp, -16
    sd zero, 0(sp)
    j 1b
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
    .option pop

    .text
/* UserTestLayout* dk_user_test_layout(void) */
    .global dk_user_test_layout
    .type dk_user_test_layout, @function
dk_user_test_layout:
    lla a0, dk_user_test_layout_table
    ret
    .size dk_user_test_layout, . - dk_user_test_layout
