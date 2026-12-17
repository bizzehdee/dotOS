/*
 * User-mode test code for the user-threads and user-kernel-isolation scenarios (#29). The kernel copies the bytes
 * between dk_user_test_image and its end into a user page, so the code is position-independent and refers to
 * nothing outside itself.
 *
 * loop (x0 = the thread's data page): fills x19-x22, x28, d8, d16 and d31 with values derived from x0, then
 * forever: counts in data[0], stores TPIDR_EL0 in data[8], and counts any register that changed in data[16].
 * read (x0 = an address): loads from it, which must fault when the address is the kernel's.
 */

    .section .rodata.dk_user_test, "a"
    .balign 16
dk_user_test_image:
user_loop:
    mov x19, x0
    add x20, x0, #1
    add x21, x0, #2
    add x22, x0, #3
    add x28, x0, #4
    fmov d8, x20
    fmov d16, x21
    fmov d31, x22
1:  ldr x9, [x19]
    add x9, x9, #1
    str x9, [x19]
    mrs x9, tpidr_el0
    str x9, [x19, #8]
    add x9, x19, #1
    cmp x9, x20
    b.ne 2f
    add x9, x19, #2
    cmp x9, x21
    b.ne 2f
    add x9, x19, #3
    cmp x9, x22
    b.ne 2f
    add x9, x19, #4
    cmp x9, x28
    b.ne 2f
    fmov x9, d8
    cmp x9, x20
    b.ne 2f
    fmov x9, d16
    cmp x9, x21
    b.ne 2f
    fmov x9, d31
    cmp x9, x22
    b.ne 2f
    b 1b
2:  ldr x9, [x19, #16]
    add x9, x9, #1
    str x9, [x19, #16]
    b 1b
user_read:
    ldr x1, [x0]
    udf #0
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
    adrp x0, dk_user_test_layout_table
    add x0, x0, :lo12:dk_user_test_layout_table
    ret
    .size dk_user_test_layout, . - dk_user_test_layout
