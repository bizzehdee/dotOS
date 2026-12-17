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
   calls Yield and counts any that came back changed in data[0]; then makes each status call and stores its status
   in data[1..8]; then ThreadExit(42). a0 and a1 (results) are not checked; t6 is the scratch register. */
user_syscalls:
    mv s0, a0
    addi ra, s0, 1
    addi gp, s0, 3
    addi t0, s0, 5
    addi t1, s0, 6
    addi t2, s0, 7
    addi s1, s0, 9
    addi a2, s0, 12
    addi a3, s0, 13
    addi a4, s0, 14
    addi a5, s0, 15
    addi a6, s0, 16
    addi s2, s0, 18
    addi s3, s0, 19
    addi s4, s0, 20
    addi s5, s0, 21
    addi s6, s0, 22
    addi s7, s0, 23
    addi s8, s0, 24
    addi s9, s0, 25
    addi s10, s0, 26
    addi s11, s0, 27
    addi t3, s0, 28
    addi t4, s0, 29
    addi t5, s0, 30
    fmv.d.x fs0, s1
    fmv.d.x ft0, s2
    fmv.d.x fa7, s3
    li a7, 4                         /* Yield */
    ecall
    addi t6, s0, 1
    bne t6, ra, 3f
    addi t6, s0, 3
    bne t6, gp, 3f
    addi t6, s0, 5
    bne t6, t0, 3f
    addi t6, s0, 6
    bne t6, t1, 3f
    addi t6, s0, 7
    bne t6, t2, 3f
    addi t6, s0, 9
    bne t6, s1, 3f
    addi t6, s0, 12
    bne t6, a2, 3f
    addi t6, s0, 13
    bne t6, a3, 3f
    addi t6, s0, 14
    bne t6, a4, 3f
    addi t6, s0, 15
    bne t6, a5, 3f
    addi t6, s0, 16
    bne t6, a6, 3f
    addi t6, s0, 18
    bne t6, s2, 3f
    addi t6, s0, 19
    bne t6, s3, 3f
    addi t6, s0, 20
    bne t6, s4, 3f
    addi t6, s0, 21
    bne t6, s5, 3f
    addi t6, s0, 22
    bne t6, s6, 3f
    addi t6, s0, 23
    bne t6, s7, 3f
    addi t6, s0, 24
    bne t6, s8, 3f
    addi t6, s0, 25
    bne t6, s9, 3f
    addi t6, s0, 26
    bne t6, s10, 3f
    addi t6, s0, 27
    bne t6, s11, 3f
    addi t6, s0, 28
    bne t6, t3, 3f
    addi t6, s0, 29
    bne t6, t4, 3f
    addi t6, s0, 30
    bne t6, t5, 3f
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
    li a7, 1                         /* DebugPrint(text, length) */
    addi a0, s0, 0x100
    ld a1, 0xF8(s0)
    ecall
    sd a0, 8(s0)
    li a7, 9                         /* no such call */
    ecall
    sd a0, 16(s0)
    li a7, 1
    slli a7, a7, 63                  /* far beyond the table */
    ecall
    sd a0, 24(s0)
    li a7, 34                        /* MemClone: reserved, not implemented */
    ecall
    sd a0, 32(s0)
    li a7, 1                         /* DebugPrint(a kernel address) */
    ld a0, 0xF0(s0)
    li a1, 8
    ecall
    sd a0, 40(s0)
    li a7, 1                         /* DebugPrint(null) */
    li a0, 0
    li a1, 8
    ecall
    sd a0, 48(s0)
    li a7, 1                         /* DebugPrint(an unmapped user address) */
    li a0, 0x10000000
    li a1, 8
    ecall
    sd a0, 56(s0)
    li a7, 1                         /* DebugPrint(too long) */
    addi a0, s0, 0x100
    li a1, 1000
    ecall
    sd a0, 64(s0)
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
    .option pop

    .text
/* UserTestLayout* dk_user_test_layout(void) */
    .global dk_user_test_layout
    .type dk_user_test_layout, @function
dk_user_test_layout:
    lla a0, dk_user_test_layout_table
    ret
    .size dk_user_test_layout, . - dk_user_test_layout
