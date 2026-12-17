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
user_read:
    ld t0, 0(a0)
    unimp
dk_user_test_image_end:

    .balign 8
dk_user_test_layout_table:
    .quad dk_user_test_image
    .quad dk_user_test_image_end
    .quad user_loop - dk_user_test_image
    .quad user_read - dk_user_test_image
    .option pop

    .text
/* UserTestLayout* dk_user_test_layout(void) */
    .global dk_user_test_layout
    .type dk_user_test_layout, @function
dk_user_test_layout:
    lla a0, dk_user_test_layout_table
    ret
    .size dk_user_test_layout, . - dk_user_test_layout
