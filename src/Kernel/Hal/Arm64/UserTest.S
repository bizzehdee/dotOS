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
   calls Yield and counts any that came back changed in data[0]; then ThreadExit(42). x0 and x1 (results) are not
   checked. The status of each refused call is checked in C# (kernel-tests, SyscallStatusTests, #114). */
user_syscalls:
    mov x19, x0
    .irp n, 2,3,4,5,6,7,9,10,11,12,13,14,15,16,17,18,20,21,22,23,24,25,26,27,28,29,30
    add x\n, x19, #\n
    .endr
    fmov d0, x2
    fmov d8, x9
    fmov d31, x30
    mov x8, #4                       /* Yield */
    svc #0
    .irp n, 2,3,4,5,6,7,9,10,11,12,13,14,15,16,17,18,20,21,22,23,24,25,26,27,28,29,30
    add x0, x19, #\n
    cmp x0, x\n
    b.ne 3f
    .endr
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
/* Return addresses (#105). sign: ThreadExit(the signature of 0x1000 under the program's key, 0 without PAC). forge: saves its return
   address, writes another over it and returns; ThreadExit(7) if it gets there. */
user_sign:
    mov x17, #0x1000
    mov x16, #0
    hint #8                          /* pacia1716 */
    lsr x0, x17, #48
    mov x8, #3
    svc #0
user_forge:
    hint #25                         /* paciasp */
    stp x29, x30, [sp, #-16]!
    adr x1, 1f
    str x1, [sp, #8]
    ldp x29, x30, [sp], #16
    hint #29                         /* autiasp */
    ret
1:  mov x0, #7
    mov x8, #3
    svc #0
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
    .quad user_sign - dk_user_test_image
    .quad user_forge - dk_user_test_image

    .text
/* UserTestLayout* dk_user_test_layout(void) */
    .global dk_user_test_layout
    .type dk_user_test_layout, @function
dk_user_test_layout:
    adrp x0, dk_user_test_layout_table
    add x0, x0, :lo12:dk_user_test_layout_table
    ret
    .size dk_user_test_layout, . - dk_user_test_layout
