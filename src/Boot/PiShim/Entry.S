/*
 * Where the Raspberry Pi's firmware starts kernel8.img (#128): the arm64 boot protocol of Linux (Documentation/arch/arm64/booting.rst),
 * so x0 = the device tree's physical address, the MMU and the data cache off, interrupts masked, at EL2. The image runs
 * wherever it was put, on a 4 KiB boundary: this relocates it. Then the MMU and the caches go on, with physical addresses as they are, before any C#.
 */

#include "Macros.S"

    .equ DESC_BLOCK,     0x1
    .equ DESC_TABLE,     0x3
    .equ DESC_NORMAL,    (1 << 10) | (3 << 8)               /* AF, inner shareable, MAIR attribute 0 */
    .equ DESC_DEVICE,    (1 << 10) | (2 << 2)               /* AF, MAIR attribute 2; and never executable: */
    .equ DESC_NO_EXECUTE_HIGH, (3 << 5)                     /* PXN and UXN, in bits 63:48 */
    .equ DESC_UXN_HIGH,  (1 << 6)
    .equ BLOCKS_OF_RAM,  504                                /* 2 MiB each: from 0x3F000000 on are the peripherals */
    .equ LOCAL_PERIPHERALS, 0x40000000
    .equ MAIR,           0x44ff                             /* as Arm64Mmu has it: write-back, non-cacheable, device */
    /* 48-bit addresses in both halves, 4 KiB pages, walks through the caches, inner shareable. */
    .equ TCR_HALF,       16 | (1 << 8) | (1 << 10) | (3 << 12)
    .equ TCR_TG1_4K,     (2 << 30)
    .equ SCTLR_ON,       SCTLR_EL1_RES1 | (1 << 0) | (1 << 2) | (1 << 12)       /* M, C, I */
    .equ CPACR_FPEN_ALL, (3 << 20)
    .equ RELATIVE,       1027                               /* R_AARCH64_RELATIVE */

    .section .head, "ax"
    .global _start
_start:
    b start
    .long 0
    .quad 0x80000                           /* where it would like to be, from a 2 MiB boundary */
    .quad pi_image_end - _start
    .quad 0xa                               /* little-endian, 4 KiB pages, anywhere in memory */
    .quad 0, 0, 0
    .ascii "ARM\x64"
    .long 0

/* Turns the MMU and the caches on, with \upper as the root of the upper half. */
    .macro MMU_ON upper
    ldr x9, =MAIR
    msr mair_el1, x9
    ldr x9, =(TCR_HALF | (TCR_HALF << 16) | TCR_TG1_4K)
    mrs x10, id_aa64mmfr0_el1
    ubfx x10, x10, #0, #3                   /* how long a physical address is */
    bfi x9, x10, #32, #3
    msr tcr_el1, x9
    adrp x9, pi_level0
    msr ttbr0_el1, x9
    msr ttbr1_el1, \upper
    isb
    tlbi vmalle1
    ic iallu
    dsb nsh
    isb
    ldr x9, =SCTLR_ON
    msr sctlr_el1, x9
    isb
    mov x9, #CPACR_FPEN_ALL                 /* .NET code uses the FP registers */
    msr cpacr_el1, x9
    adrp x9, pi_vectors
    add x9, x9, :lo12:pi_vectors
    msr vbar_el1, x9
    isb
    .endm

    .text
start:
    msr daifset, #0xf
    mov x19, x0
    mrs x9, CurrentEL
    cmp x9, #(2 << 2)
    b.ne 1f
    LEAVE_EL2 1f

    /* Linked at 0, so where it is is how far it was moved. */
1:  adrp x20, _start
    adrp x10, pi_relocations
    add x10, x10, :lo12:pi_relocations
    adrp x11, pi_relocations_end
    add x11, x11, :lo12:pi_relocations_end
2:  cmp x10, x11
    b.hs 3f
    ldp x12, x13, [x10], #16
    ldr x14, [x10], #8
    cmp w13, #RELATIVE
    b.ne hang
    add x14, x14, x20
    str x14, [x20, x12]
    b 2b

    /* Memory below the peripherals as it is, by 2 MiB; the peripherals, and those of the CPUs from 1 GiB on, as devices. */
3:  adrp x10, pi_level0
    adrp x11, pi_level1
    adrp x12, pi_level2
    orr x9, x11, #DESC_TABLE
    str x9, [x10]
    orr x9, x12, #DESC_TABLE
    str x9, [x11]
    ldr x9, =(LOCAL_PERIPHERALS | DESC_DEVICE | DESC_BLOCK)
    movk x9, #DESC_NO_EXECUTE_HIGH, lsl #48
    str x9, [x11, #8]
    mov x13, #0
4:  lsl x9, x13, #21
    cmp x13, #BLOCKS_OF_RAM
    b.hs 5f
    mov x14, #(DESC_NORMAL | DESC_BLOCK)
    movk x14, #DESC_UXN_HIGH, lsl #48
    b 6f
5:  mov x14, #(DESC_DEVICE | DESC_BLOCK)
    movk x14, #DESC_NO_EXECUTE_HIGH, lsl #48
6:  orr x9, x9, x14
    str x9, [x12, x13, lsl #3]
    add x13, x13, #1
    cmp x13, #512
    b.lo 4b

    /* What was written went past the caches: they may hold nothing of it from before. */
    dsb sy
    adrp x10, _start
    adrp x11, pi_image_end
7:  dc ivac, x10
    add x10, x10, #16                       /* the shortest line that there can be */
    cmp x10, x11
    b.lo 7b
    dsb sy

    adrp x10, pi_no_table
    mov x12, x10
    MMU_ON x12

    msr spsel, #1
    adrp x9, pi_stack_top
    add x9, x9, :lo12:pi_stack_top
    mov sp, x9
    mov x29, xzr
    mov x30, xzr
    mov x0, x19
    adrp x1, _start
    adrp x2, pi_image_end
    adrp x3, pi_kernel
    adrp x4, pi_kernel_end
    add x4, x4, :lo12:pi_kernel_end
    sub x4, x4, x3
    bl pi_main
hang:
    wfi
    b hang
    .ltorg

/*
 * Where another CPU comes out of the firmware's loop, as the first one did. It takes what pi_next_cpu says: the root of the kernel's
 * half, its stack and its limine_mp_info, all but the first at their addresses in that half. It says that it is there, and waits for goto_address.
 */
    .global pi_secondary
pi_secondary:
    msr daifset, #0xf
    mrs x9, CurrentEL
    cmp x9, #(2 << 2)
    b.ne 1f
    LEAVE_EL2 1f
1:  adrp x20, pi_next_cpu
    add x20, x20, :lo12:pi_next_cpu
    ldr x12, [x20]
    MMU_ON x12
    msr spsel, #1
    ldp x9, x19, [x20, #8]
    mov sp, x9
    mov x9, #1
    stlr x9, [x20]
    add x10, x19, #24
2:  yield
    ldar x9, [x10]
    cbz x9, 2b
    mov x0, x19
    mov x29, xzr
    mov x30, xzr
    br x9
    .ltorg

/* ulong pi_secondary_address(void), PiNextCpu* pi_next_cpu_address(void) */
    LEAF pi_secondary_address, "adr x0, pi_secondary"

    .global pi_next_cpu_address
pi_next_cpu_address:
    adrp x0, pi_next_cpu
    add x0, x0, :lo12:pi_next_cpu
    ret

/* void pi_use_kernel_tables(ulong root) */
    .global pi_use_kernel_tables
pi_use_kernel_tables:
    dsb ishst
    msr ttbr1_el1, x0
    isb
    tlbi vmalle1
    dsb nsh
    isb
    ret

/* void pi_enter_kernel(ulong entry, ulong stack) */
    .global pi_enter_kernel
pi_enter_kernel:
    mov sp, x1
    mov x29, xzr
    mov x30, xzr
    br x0

/* void pi_clean(ulong start, ulong bytes): to memory itself, and out of the caches; for what looks past them. */
    .global pi_clean
pi_clean:
    add x1, x0, x1
    bic x0, x0, #15
1:  dc civac, x0
    add x0, x0, #16
    cmp x0, x1
    b.lo 1b
    dsb sy
    ret

/* void pi_sync_code(ulong start, ulong bytes): code was written there. */
    .global pi_sync_code
pi_sync_code:
    add x1, x0, x1
1:  dc cvau, x0
    add x0, x0, #16
    cmp x0, x1
    b.lo 1b
    dsb ish
    ic ialluis
    dsb ish
    isb
    ret

    LEAF pi_wake_others, "sev"
    LEAF pi_barrier, "dsb sy"
    LEAF pi_read32, "ldr w0, [x0]"
    LEAF pi_write32, "str w1, [x0]"
    LEAF pi_read_mpidr, "mrs x0, mpidr_el1"
    LEAF pi_read_counter, "mrs x0, cntpct_el0"
    LEAF pi_read_counter_frequency, "mrs x0, cntfrq_el0"
    LEAF pi_hang, "b hang"

/* A bounds check that failed, and a null reference: ILC's code comes here. */
    .global RhpFallbackFailFast
    .global dk_fail
RhpFallbackFailFast:
dk_fail:
    brk #0

/* Any exception is the end. */
    .balign 2048
pi_vectors:
    .rept 16
    .balign 128
    mrs x0, esr_el1
    mrs x1, elr_el1
    mrs x2, far_el1
    adrp x3, _start
    sub x1, x1, x3                          /* where kernel8.elf has it */
    bl pi_fault
    b hang
    .endr

    .section .rodata.kernel, "a"
    .balign 4096
pi_kernel:
    .incbin KERNEL_FILE
pi_kernel_end:

    .bss
    .balign 4096
pi_level0: .skip 4096
pi_level1: .skip 4096
pi_level2: .skip 4096
pi_no_table: .skip 4096
    .skip 16 * 1024
pi_stack_top:
    .balign 64
pi_next_cpu: .skip 64
