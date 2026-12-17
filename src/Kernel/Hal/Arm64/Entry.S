/*
 * arm64 kernel entry. Limine (base revision 6) jumps here with the MMU on, 4 KiB granule, 4-level
 * paging (T0SZ = 16), interrupts masked, at EL1 or at EL2 with VHE, and with FP/SIMD disabled
 * (CPACR_EL1 = 0). Before any C# runs, this stub:
 *   1. enables FP/SIMD, which .NET code uses;
 *   2. maps the PL011 UART's 4 KiB page (QEMU virt, physical 0x0900_0000) at the same address through
 *      TTBR0, which Limine leaves to the kernel. Limine's higher-half direct map has no MMIO from
 *      base revision 3 on;
 *   3. selects SP_ELx, moves onto the kernel's own stack and calls kmain(requests, image layout).
 * At EL2 with VHE, the *_EL1 register names below access the EL2 registers, so only AT and TLBI
 * need an EL2 form.
 */

    .equ PL011_BASE,      0x09000000
    .equ CPACR_FPEN_ALL,  (3 << 20)
    .equ TCR_T0SZ_MASK,   0x3f
    .equ TCR_T0SZ_4LEVEL, 16
    .equ MAIR_ATTR2_MASK, (0xff << 16)      /* Attr2 = 0x00: Device-nGnRnE */
    .equ PAR_F,           1
    .equ PA_MASK,         0x0000fffffffff000
    .equ DESC_TABLE,      0x3               /* valid table descriptor (levels 0-2) */
    .equ DESC_PAGE,       0x3               /* valid page descriptor (level 3) */
    .equ DESC_ATTRINDX_2, (2 << 2)
    .equ DESC_AF,         (1 << 10)
    .equ DESC_PXN,        (1 << 53)
    .equ DESC_UXN,        (1 << 54)
    .equ PL011_L2_INDEX,  (PL011_BASE >> 21) & 0x1ff
    .equ PL011_L3_INDEX,  (PL011_BASE >> 12) & 0x1ff

    .text
    .global _start
    .type _start, @function
_start:
    /* 1. FP/SIMD on for EL1 and EL0; TPIDR_EL1, the per-CPU pointer (#24), 0 until the kernel sets it. */
    mrs x9, cpacr_el1
    orr x9, x9, #CPACR_FPEN_ALL
    msr cpacr_el1, x9
    msr tpidr_el1, xzr
    isb

    /* Only the 4-level layout is handled; any other means Limine changed its default. */
    mrs x9, tcr_el1
    and x9, x9, #TCR_T0SZ_MASK
    cmp x9, #TCR_T0SZ_4LEVEL
    b.ne .Lhang

    /* 2a. Physical addresses of the four tables, through AT. x14 = 1 when running at EL2. */
    mrs x14, CurrentEL
    lsr x14, x14, #2
    cmp x14, #2
    cset x14, eq
    adrp x0, dk_pl011_l0
    add x0, x0, :lo12:dk_pl011_l0
    bl .Lphys
    mov x10, x0
    adrp x0, dk_pl011_l1
    add x0, x0, :lo12:dk_pl011_l1
    bl .Lphys
    mov x11, x0
    adrp x0, dk_pl011_l2
    add x0, x0, :lo12:dk_pl011_l2
    bl .Lphys
    mov x12, x0
    adrp x0, dk_pl011_l3
    add x0, x0, :lo12:dk_pl011_l3
    bl .Lphys
    mov x13, x0

    /* 2b. Fill the entries, writing through the tables' virtual addresses. */
    adrp x0, dk_pl011_l0
    add x0, x0, :lo12:dk_pl011_l0
    orr x9, x11, #DESC_TABLE
    str x9, [x0]                            /* L0[0] -> L1 */
    adrp x0, dk_pl011_l1
    add x0, x0, :lo12:dk_pl011_l1
    orr x9, x12, #DESC_TABLE
    str x9, [x0]                            /* L1[0] -> L2 */
    adrp x0, dk_pl011_l2
    add x0, x0, :lo12:dk_pl011_l2
    orr x9, x13, #DESC_TABLE
    str x9, [x0, #(PL011_L2_INDEX * 8)]     /* L2[72] -> L3 */
    adrp x0, dk_pl011_l3
    add x0, x0, :lo12:dk_pl011_l3
    ldr x9, =(PL011_BASE | DESC_UXN | DESC_PXN | DESC_AF | DESC_ATTRINDX_2 | DESC_PAGE)
    str x9, [x0, #(PL011_L3_INDEX * 8)]     /* L3[0]: the UART page, device memory, never executable */

    /* 2c. MAIR Attr2 = Device-nGnRnE. Limine guarantees attributes 2-7 unused at base revision 6. */
    mrs x9, mair_el1
    bic x9, x9, #MAIR_ATTR2_MASK
    msr mair_el1, x9

    /* 2d. Make the table writes visible to the walker, switch TTBR0, and drop stale TLB entries. */
    dsb ishst
    msr ttbr0_el1, x10
    isb
    cbnz x14, 1f
    tlbi vmalle1
    b 2f
1:  tlbi alle2
2:  dsb ish
    isb

    /* 3. Move onto the kernel's own stack (Hal/Common/BootStack.S): Limine's is reclaimable memory.
       Limine enters with PSTATE.SP = 0, running on SP_EL0, but an exception taken to this EL always
       switches to SP_ELx; selecting SP_ELx first makes the boot stack the one traps use too.
       AAPCS64: x0 = the requests block, x1 = the image layout; x29 = x30 = 0 ends every backtrace. */
    msr spsel, #1
    adrp x9, dk_boot_stack_top
    add x9, x9, :lo12:dk_boot_stack_top
    mov sp, x9
    adrp x0, dk_limine_requests
    add x0, x0, :lo12:dk_limine_requests
    adrp x1, dk_image_layout
    add x1, x1, :lo12:dk_image_layout
    mov x29, xzr
    mov x30, xzr
    bl kmain

.Lhang:
    wfi
    b .Lhang

/* x0 = virtual address -> x0 = its page's physical address; hangs if it does not translate.
   Uses x9; reads x14 (1 = EL2). */
.Lphys:
    cbnz x14, 1f
    at s1e1r, x0
    b 2f
1:  at s1e2r, x0
2:  isb
    mrs x9, par_el1
    tbnz x9, #0, .Lhang                     /* PAR_EL1.F: translation failed */
    and x0, x9, #PA_MASK
    ret
    .size _start, . - _start
    .ltorg

    /* The four translation tables, page aligned and zeroed by the loader (.bss). */
    .bss
    .balign 4096
dk_pl011_l0: .skip 4096
dk_pl011_l1: .skip 4096
dk_pl011_l2: .skip 4096
dk_pl011_l3: .skip 4096

/*
 * Where Limine sends each other CPU once the kernel writes its goto_address (#24): x0 = its
 * limine_mp_info, on a Limine stack in SP_EL0, with Limine's tables and FP/SIMD off, as _start began.
 * FP/SIMD goes on, SP_ELx is selected keeping the same stack, then dk_ap_main(CpuLocal*) runs, which
 * moves onto the kernel's tables and a stack of its own and never returns. extra_argument is at offset 32.
 */
    .text
    .global dk_ap_entry
    .type dk_ap_entry, @function
dk_ap_entry:
    mrs x9, cpacr_el1
    orr x9, x9, #CPACR_FPEN_ALL
    msr cpacr_el1, x9
    msr tpidr_el1, xzr
    isb
    mov x9, sp
    msr spsel, #1
    mov sp, x9
    ldr x0, [x0, #32]
    mov x29, xzr
    mov x30, xzr
    bl dk_ap_main
1:  wfi
    b 1b
    .size dk_ap_entry, . - dk_ap_entry
