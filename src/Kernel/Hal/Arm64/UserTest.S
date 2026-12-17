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
/* syscalls (x0 = the data page, #28): fills every register the syscall ABI keeps with a value derived from x0,
   calls Yield and counts any that came back changed in data[0]; then makes each status call and stores its status
   in data[1..8]; then ThreadExit(42). x0 and x1 (results) are not checked. */
user_syscalls:
    mov x19, x0
    add x2, x19, #2
    add x3, x19, #3
    add x4, x19, #4
    add x5, x19, #5
    add x6, x19, #6
    add x7, x19, #7
    add x9, x19, #9
    add x10, x19, #10
    add x11, x19, #11
    add x12, x19, #12
    add x13, x19, #13
    add x14, x19, #14
    add x15, x19, #15
    add x16, x19, #16
    add x17, x19, #17
    add x18, x19, #18
    add x20, x19, #20
    add x21, x19, #21
    add x22, x19, #22
    add x23, x19, #23
    add x24, x19, #24
    add x25, x19, #25
    add x26, x19, #26
    add x27, x19, #27
    add x28, x19, #28
    add x29, x19, #29
    add x30, x19, #30
    fmov d0, x2
    fmov d8, x9
    fmov d31, x30
    mov x8, #4                       /* Yield */
    svc #0
    add x0, x19, #2
    cmp x0, x2
    b.ne 3f
    add x0, x19, #3
    cmp x0, x3
    b.ne 3f
    add x0, x19, #4
    cmp x0, x4
    b.ne 3f
    add x0, x19, #5
    cmp x0, x5
    b.ne 3f
    add x0, x19, #6
    cmp x0, x6
    b.ne 3f
    add x0, x19, #7
    cmp x0, x7
    b.ne 3f
    add x0, x19, #9
    cmp x0, x9
    b.ne 3f
    add x0, x19, #10
    cmp x0, x10
    b.ne 3f
    add x0, x19, #11
    cmp x0, x11
    b.ne 3f
    add x0, x19, #12
    cmp x0, x12
    b.ne 3f
    add x0, x19, #13
    cmp x0, x13
    b.ne 3f
    add x0, x19, #14
    cmp x0, x14
    b.ne 3f
    add x0, x19, #15
    cmp x0, x15
    b.ne 3f
    add x0, x19, #16
    cmp x0, x16
    b.ne 3f
    add x0, x19, #17
    cmp x0, x17
    b.ne 3f
    add x0, x19, #18
    cmp x0, x18
    b.ne 3f
    add x0, x19, #20
    cmp x0, x20
    b.ne 3f
    add x0, x19, #21
    cmp x0, x21
    b.ne 3f
    add x0, x19, #22
    cmp x0, x22
    b.ne 3f
    add x0, x19, #23
    cmp x0, x23
    b.ne 3f
    add x0, x19, #24
    cmp x0, x24
    b.ne 3f
    add x0, x19, #25
    cmp x0, x25
    b.ne 3f
    add x0, x19, #26
    cmp x0, x26
    b.ne 3f
    add x0, x19, #27
    cmp x0, x27
    b.ne 3f
    add x0, x19, #28
    cmp x0, x28
    b.ne 3f
    add x0, x19, #29
    cmp x0, x29
    b.ne 3f
    add x0, x19, #30
    cmp x0, x30
    b.ne 3f
    fmov x0, d0
    cmp x0, x2
    b.ne 3f
    fmov x0, d8
    cmp x0, x9
    b.ne 3f
    fmov x0, d31
    cmp x0, x30
    b.ne 3f
    cmp x8, #4
    b.ne 3f
    b 4f
3:  ldr x0, [x19]
    add x0, x0, #1
    str x0, [x19]
4:
    mov x8, #1                       /* DebugPrint(text, length) */
    add x0, x19, #0x100
    ldr x1, [x19, #0xF8]
    svc #0
    str x0, [x19, #8]
    mov x8, #9                       /* no such call */
    svc #0
    str x0, [x19, #16]
    movz x8, #0x8000, lsl #48        /* far beyond the table */
    svc #0
    str x0, [x19, #24]
    mov x8, #34                      /* MemClone: reserved, not implemented */
    svc #0
    str x0, [x19, #32]
    mov x8, #1                       /* DebugPrint(a kernel address) */
    ldr x0, [x19, #0xF0]
    mov x1, #8
    svc #0
    str x0, [x19, #40]
    mov x8, #1                       /* DebugPrint(null) */
    mov x0, #0
    mov x1, #8
    svc #0
    str x0, [x19, #48]
    mov x8, #1                       /* DebugPrint(an unmapped user address) */
    movz x0, #0x1000, lsl #16
    mov x1, #8
    svc #0
    str x0, [x19, #56]
    mov x8, #1                       /* DebugPrint(too long) */
    add x0, x19, #0x100
    mov x1, #1000
    svc #0
    str x0, [x19, #64]
    mov x8, #3                       /* ThreadExit(42) */
    mov x0, #42
    svc #0
    udf #0
user_read:
    ldr x1, [x0]
    udf #0
/* Faults (#31), one each: a write to the code itself, a jump to the data page (first argument: not executable),
   an invalid instruction, a privileged one, a breakpoint, and a stack overflow into the unmapped page below the
   stack. user_read covers reads of unmapped and kernel addresses. */
user_fault_write_code:
    adr x1, user_fault_write_code
    strb wzr, [x1]
    udf #0
user_fault_execute:
    br x0
user_fault_invalid:
    udf #0
user_fault_privileged:
    mrs x0, ttbr0_el1
    udf #0
user_fault_breakpoint:
    brk #0
user_fault_stack:
1:  stp x0, x1, [sp, #-16]!
    b 1b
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
    adrp x0, dk_user_test_layout_table
    add x0, x0, :lo12:dk_user_test_layout_table
    ret
    .size dk_user_test_layout, . - dk_user_test_layout
