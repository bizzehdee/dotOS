/* arm64 instructions the C# HAL calls through [RuntimeImport]. AAPCS64 calling convention.
   Routines that can trap (MMIO, udf) build a frame record first, so the panic's frame-record walk
   (wiki page Traps-and-panics) names their caller; the others are leaves that never fault. */

#include "Macros.S"

    .text

/* Device registers: one access of exactly the width asked for, which the JIT can neither merge, split nor reorder.
   uint dk_mmio_read32(ulong address), void dk_mmio_write32(ulong address, uint value), and so on. They stay together: a
   fault in one of them, while firmware's code asked for the access (#63), is told by where it happened. */
    LEAF dk_mmio_read8, "ldrb w0, [x0]"

    LEAF dk_mmio_read16, "ldrh w0, [x0]"

    LEAF dk_mmio_read32, "ldr w0, [x0]"

    LEAF dk_mmio_read64, "ldr x0, [x0]"

    LEAF dk_mmio_write8, "strb w1, [x0]"

    LEAF dk_mmio_write16, "strh w1, [x0]"

    LEAF dk_mmio_write32, "str w1, [x0]"

    LEAF dk_mmio_write64, "str x1, [x0]"
dk_mmio_stubs_end:

/* ulong dk_mmio_first(void), ulong dk_mmio_end(void): where the stubs above start and end. */
    LEAF dk_mmio_first, "adr x0, dk_mmio_read8"

    LEAF dk_mmio_end, "adr x0, dk_mmio_stubs_end"

/* ulong dk_psci_hvc(ulong function, ulong, ulong, ulong) and dk_psci_smc, the same: a PSCI call with up to three arguments, through the hypervisor or
   the secure monitor. They are in x0 to x3 already, and x0 has the result. */
    .global dk_psci_hvc
    .type dk_psci_hvc, @function
dk_psci_hvc:
    hvc #0
    ret
    .size dk_psci_hvc, . - dk_psci_hvc

    .global dk_psci_smc
    .type dk_psci_smc, @function
dk_psci_smc:
    smc #0
    ret
    .size dk_psci_smc, . - dk_psci_smc

/* void dk_arm64_clear_branches(ulong call): the firmware's call that clears the branch predictors (#113): its number, and bit 32 for hvc
   rather than smc. Changes x0 to x3 only (SMCCC 1.1). */
    .global dk_arm64_clear_branches
    .type dk_arm64_clear_branches, @function
dk_arm64_clear_branches:
    tbnz x0, #32, 1f
    smc #0
    ret
1:  mov w0, w0
    hvc #0
    ret
    .size dk_arm64_clear_branches, . - dk_arm64_clear_branches

/* void dk_halt_forever(void): wait for interrupts (all masked) forever; never returns. */
    .global dk_halt_forever
    .type dk_halt_forever, @function
dk_halt_forever:
1:  wfi
    b 1b
    .size dk_halt_forever, . - dk_halt_forever

/* ulong dk_read_<register>(void): the identification registers the kernel decodes. */
    .macro READ_SYSREG name, register
    .global dk_read_\name
    .type dk_read_\name, @function
dk_read_\name:
    mrs x0, \register
    ret
    .size dk_read_\name, . - dk_read_\name
    .endm

    READ_SYSREG midr, midr_el1
    READ_SYSREG hcr_el2, hcr_el2            /* only at EL2 */
    READ_SYSREG id_aa64pfr0, id_aa64pfr0_el1
    READ_SYSREG id_aa64pfr1, id_aa64pfr1_el1
    READ_SYSREG id_aa64isar0, id_aa64isar0_el1
    READ_SYSREG id_aa64isar1, id_aa64isar1_el1
    READ_SYSREG id_aa64isar2, S3_0_C0_C6_2
    READ_SYSREG id_aa64mmfr1, id_aa64mmfr1_el1
    /* At EL2 with VHE, SCTLR_EL1 names SCTLR_EL2, which has the same WXN bit. */
    READ_SYSREG sctlr, sctlr_el1
    /* The cache line size, for DMA cache maintenance (#54). */
    READ_SYSREG ctr, ctr_el0

/* void dk_dcache_clean(ulong address), dk_dcache_clean_invalidate(ulong address), dk_dsb_sy(void): DMA to devices that
   do not snoop the caches (#54); the C# side loops over the lines. */
    LEAF dk_dcache_clean, "dc cvac, x0"
    LEAF dk_dcache_clean_invalidate, "dc civac, x0"
    LEAF dk_dsb_sy, "dsb sy"

/* void dk_dcache_clean_pou(ulong address), void dk_icache_synchronise(void): makes written code visible to instruction
   fetch (#116, Arm ARM B2.2.5). The first cleans one data cache line to the point of unification; the second waits for the
   cleans, drops every instruction cache in the inner shareable domain, waits for that, and refetches here. */
    LEAF dk_dcache_clean_pou, "dc cvau, x0"

    .global dk_icache_synchronise
    .type dk_icache_synchronise, @function
dk_icache_synchronise:
    dsb ish
    ic ialluis
    dsb ish
    isb
    ret
    .size dk_icache_synchronise, . - dk_icache_synchronise

/* void dk_write_sctlr(ulong value) */
    .global dk_write_sctlr
    .type dk_write_sctlr, @function
dk_write_sctlr:
    msr sctlr_el1, x0
    isb
    ret
    .size dk_write_sctlr, . - dk_write_sctlr

/* void dk_enable_pan(void): PSTATE.PAN = 1. ARMv8.1; call only when ID_AA64MMFR1_EL1.PAN says so. */
    .arch armv8.1-a
    LEAF dk_enable_pan, "msr pan, #1"
    .arch armv8-a

/* void dk_tlb_invalidate_all(void): drops every TLB entry of this translation regime, at EL1 or at
   EL2 with VHE, and waits until the walker sees it. Needed after a change to SCTLR.WXN, which the TLB
   may cache. */
    .global dk_tlb_invalidate_all
    .type dk_tlb_invalidate_all, @function
dk_tlb_invalidate_all:
    dsb ishst
    mrs x9, CurrentEL
    cmp x9, #(2 << 2)
    b.eq 1f
    tlbi vmalle1
    b 2f
1:  tlbi alle2
2:  dsb ish
    isb
    ret
    .size dk_tlb_invalidate_all, . - dk_tlb_invalidate_all

/* void dk_set_vector_base(void): points VBAR_EL1 at dk_arm64_vectors (Hal/Arm64/TrapVectors.S). */
    .global dk_set_vector_base
    .type dk_set_vector_base, @function
dk_set_vector_base:
    adrp x9, dk_arm64_vectors
    add x9, x9, :lo12:dk_arm64_vectors
    msr vbar_el1, x9
    isb
    ret
    .size dk_set_vector_base, . - dk_set_vector_base

/* void dk_arm64_set_stepping(ulong debugControl): opens the OS Lock and writes MDSCR_EL1 (#194). */
    .global dk_arm64_set_stepping
    .type dk_arm64_set_stepping, @function
dk_arm64_set_stepping:
    msr oslar_el1, xzr
    msr mdscr_el1, x0
    isb
    ret
    .size dk_arm64_set_stepping, . - dk_arm64_set_stepping

/* void dk_arm64_start_signing(ulong keyLow, ulong keyHigh, void (*next)(void*, void*), void* first, void* second): signs return
   addresses with this key from now on (#105) and calls next, which must not return: the functions below it on the stack have not
   signed theirs. Only on a CPU with PAC. */
    .global dk_arm64_start_signing
    .type dk_arm64_start_signing, @function
dk_arm64_start_signing:
    adrp x9, dk_arm64_return_key
    add x9, x9, :lo12:dk_arm64_return_key
    stp x0, x1, [x9]
    WRITE_KEY x0, x1
    mrs x9, sctlr_el1
    orr x9, x9, #SCTLR_SIGN_WITH_A
    msr sctlr_el1, x9
    isb
    mov x9, x2
    mov x0, x3
    mov x1, x4
    blr x9
    udf #0
    .size dk_arm64_start_signing, . - dk_arm64_start_signing

/* ulong dk_arm64_strip(ulong address): a return address without its signature. */
    .global dk_arm64_strip
    .type dk_arm64_strip, @function
dk_arm64_strip:
    mov x9, x30
    mov x30, x0
    hint #7                         /* xpaclri */
    mov x0, x30
    mov x30, x9
    ret
    .size dk_arm64_strip, . - dk_arm64_strip

/* void dk_invalid_instruction(void): udf #0, permanently undefined, which raises an
   unknown-reason synchronous exception (ESR EC 0x00). */
    .global dk_invalid_instruction
    .type dk_invalid_instruction, @function
dk_invalid_instruction:
    stp x29, x30, [sp, #-16]!
    mov x29, sp
    udf #0
    .size dk_invalid_instruction, . - dk_invalid_instruction

/* ulong dk_read_frame_pointer(void): x29, the caller's frame record. */
    LEAF dk_read_frame_pointer, "mov x0, x29"

/* ulong dk_read_ttbr1(void), ulong dk_read_tcr(void): the kernel half's root and its controls. */
    LEAF dk_read_ttbr1, "mrs x0, ttbr1_el1"

    LEAF dk_read_tcr, "mrs x0, tcr_el1"

/* void dk_switch_page_tables(ulong root): TTBR1 = root (ASID 0), then drops every TLB entry of this
   translation regime, at EL1 or at EL2 with VHE. The table writes are made visible to the walker first. */
    .global dk_switch_page_tables
    .type dk_switch_page_tables, @function
dk_switch_page_tables:
    dsb ishst
    msr ttbr1_el1, x0
    isb
    mrs x9, CurrentEL
    cmp x9, #(2 << 2)
    b.eq 1f
    tlbi vmalle1
    b 2f
1:  tlbi alle2
2:  dsb nsh
    isb
    ret
    .size dk_switch_page_tables, . - dk_switch_page_tables

/* void dk_invalidate_page(ulong address): this CPU's entries for one page, any ASID. */
    .global dk_invalidate_page
    .type dk_invalidate_page, @function
dk_invalidate_page:
    dsb ishst
    lsr x0, x0, #12
    and x0, x0, #0xfffffffffff          /* VA[55:12] in bits 43:0 */
    mrs x9, CurrentEL
    cmp x9, #(2 << 2)
    b.eq 1f
    tlbi vaae1, x0
    b 2f
1:  tlbi vae2, x0
2:  dsb nsh
    isb
    ret
    .size dk_invalidate_page, . - dk_invalidate_page

/* ulong dk_read_mair(void), void dk_write_mair(ulong value): the memory attribute indirection
   register (MAIR_EL1, or MAIR_EL2 at EL2 with VHE). */
    LEAF dk_read_mair, "mrs x0, mair_el1"

    .global dk_write_mair
    .type dk_write_mair, @function
dk_write_mair:
    msr mair_el1, x0
    isb
    ret
    .size dk_write_mair, . - dk_write_mair

/* int dk_read_rndr(ulong* value): one read of RNDR (S3_3_C2_C4_0, FEAT_RNG), spelled by encoding so the
   file needs no .arch above ARMv8.0. 1 and the value on success, 0 when it set Z (no value yet). */
    .global dk_read_rndr
    .type dk_read_rndr, @function
dk_read_rndr:
    mrs x1, s3_3_c2_c4_0
    b.eq 1f
    str x1, [x0]
    mov w0, #1
    ret
1:  mov w0, #0
    ret
    .size dk_read_rndr, . - dk_read_rndr

/* ulong dk_read_cntvct(void): the virtual counter, after an isb so it is not read early. */
    .global dk_read_cntvct
    .type dk_read_cntvct, @function
dk_read_cntvct:
    isb
    mrs x0, cntvct_el0
    ret
    .size dk_read_cntvct, . - dk_read_cntvct

/* void dk_interrupts_enable(void), void dk_interrupts_disable(void): PSTATE.I, the IRQ mask. */
    LEAF dk_interrupts_enable, "msr daifclr, #2"

    LEAF dk_interrupts_disable, "msr daifset, #2"

/* uint dk_interrupts_save_disable(void): 1 if IRQs were unmasked (DAIF.I, bit 7, clear), then masks them. */
    .global dk_interrupts_save_disable
    .type dk_interrupts_save_disable, @function
dk_interrupts_save_disable:
    mrs x0, daif
    msr daifset, #2
    ubfx x0, x0, #7, #1
    eor x0, x0, #1
    ret
    .size dk_interrupts_save_disable, . - dk_interrupts_save_disable

/* uint dk_interrupts_enabled(void): 1 if DAIF.I is clear. */
    .global dk_interrupts_enabled
    .type dk_interrupts_enabled, @function
dk_interrupts_enabled:
    mrs x0, daif
    ubfx x0, x0, #7, #1
    eor x0, x0, #1
    ret
    .size dk_interrupts_enabled, . - dk_interrupts_enabled

/* void dk_spin_wait_hint(void): yield, the spin-wait hint (under QEMU it lets another vCPU run). */
    LEAF dk_spin_wait_hint, "yield"

/* void dk_wait_for_interrupt(void): called with IRQs masked. wfi wakes on a pending interrupt even
   while it is masked, so none is lost; unmasking then lets it be taken (the isb makes the unmask take
   effect before the mask comes back). */
    .global dk_wait_for_interrupt
    .type dk_wait_for_interrupt, @function
dk_wait_for_interrupt:
    wfi
    msr daifclr, #2
    isb
    msr daifset, #2
    ret
    .size dk_wait_for_interrupt, . - dk_wait_for_interrupt

/* uint dk_read_current_el(void): the exception level the kernel runs at (1, or 2 under VHE). */
    .global dk_read_current_el
    .type dk_read_current_el, @function
dk_read_current_el:
    mrs x0, CurrentEL
    ubfx x0, x0, #2, #2
    ret
    .size dk_read_current_el, . - dk_read_current_el

/* ulong dk_read_mpidr(void) */
    LEAF dk_read_mpidr, "mrs x0, mpidr_el1"

/*
 * The GICv3 CPU interface's system registers, by encoding (GIC architecture specification, ICC_*_EL1),
 * so the assembler needs no GIC extension. void dk_gic_enable_system_registers(void) sets ICC_SRE_EL1.SRE;
 * the others write or read one register.
 */
    .global dk_gic_enable_system_registers
    .type dk_gic_enable_system_registers, @function
dk_gic_enable_system_registers:
    mrs x0, S3_0_C12_C12_5          /* ICC_SRE_EL1 */
    orr x0, x0, #1
    msr S3_0_C12_C12_5, x0
    isb
    ret
    .size dk_gic_enable_system_registers, . - dk_gic_enable_system_registers

    LEAF dk_gic_write_pmr, "msr S3_0_C4_C6_0, x0"   /* ICC_PMR_EL1 */

    LEAF dk_gic_write_bpr1, "msr S3_0_C12_C12_3, x0"   /* ICC_BPR1_EL1 */

    .global dk_gic_write_igrpen1
    .type dk_gic_write_igrpen1, @function
dk_gic_write_igrpen1:
    msr S3_0_C12_C12_7, x0          /* ICC_IGRPEN1_EL1 */
    isb
    ret
    .size dk_gic_write_igrpen1, . - dk_gic_write_igrpen1

    LEAF dk_gic_read_iar1, "mrs x0, S3_0_C12_C12_0"   /* ICC_IAR1_EL1 */

    LEAF dk_gic_write_eoir1, "msr S3_0_C12_C12_1, x0"   /* ICC_EOIR1_EL1 */

/* The EL1 virtual timer (at EL2 under VHE these names reach the EL2 virtual timer).
   ulong dk_read_cntfrq(void), void dk_write_cntv_ctl(ulong), void dk_write_cntv_cval(ulong) */
    LEAF dk_read_cntfrq, "mrs x0, cntfrq_el0"

    .global dk_write_cntv_ctl
    .type dk_write_cntv_ctl, @function
dk_write_cntv_ctl:
    msr cntv_ctl_el0, x0
    isb
    ret
    .size dk_write_cntv_ctl, . - dk_write_cntv_ctl

    LEAF dk_write_cntv_cval, "msr cntv_cval_el0, x0"

/* ulong dk_ap_entry_address(void): where Limine sends the other CPUs (Entry.S). */
    LEAF dk_ap_entry_address, "adr x0, dk_ap_entry"

/* void dk_set_cpu_local(CpuLocal*), CpuLocal* dk_cpu_local(void): TPIDR_EL1. */
    LEAF dk_set_cpu_local, "msr tpidr_el1, x0"

    LEAF dk_cpu_local, "mrs x0, tpidr_el1"

/* void dk_invalidate_page_everywhere(ulong address): every CPU's entries for one page, any ASID, by
   broadcast to the inner shareable domain (#24): the TLBI's IS form, then dsb ish, which waits until
   every CPU has done it. */
    .global dk_invalidate_page_everywhere
    .type dk_invalidate_page_everywhere, @function
dk_invalidate_page_everywhere:
    dsb ishst
    lsr x0, x0, #12
    and x0, x0, #0xfffffffffff          /* VA[55:12] in bits 43:0 */
    mrs x9, CurrentEL
    cmp x9, #(2 << 2)
    b.eq 1f
    tlbi vaae1is, x0
    b 2f
1:  tlbi vae2is, x0
2:  dsb ish
    isb
    ret
    .size dk_invalidate_page_everywhere, . - dk_invalidate_page_everywhere

/* ulong dk_read_ttbr0(void), void dk_write_ttbr0(ulong value): TTBR0_EL1, which holds the boot CPU's
   UART mapping (Entry.S); each other CPU copies it before it writes to the console (#24). */
    LEAF dk_read_ttbr0, "mrs x0, ttbr0_el1"

    .global dk_write_ttbr0
    .type dk_write_ttbr0, @function
dk_write_ttbr0:
    dsb ishst                       /* the new root's table writes reach the walker first (#29) */
    msr ttbr0_el1, x0
    isb
    ret
    .size dk_write_ttbr0, . - dk_write_ttbr0

/* void dk_gic_send_sgi1(ulong value): ICC_SGI1R_EL1 (S3_0_C12_C11_5). The dsb makes the sender's earlier
   stores (the IPI's reason) visible before the SGI can arrive, as Linux does; the isb makes the write
   take effect before returning. */
    .global dk_gic_send_sgi1
    .type dk_gic_send_sgi1, @function
dk_gic_send_sgi1:
    dsb ish
    msr S3_0_C12_C11_5, x0
    isb
    ret
    .size dk_gic_send_sgi1, . - dk_gic_send_sgi1

/* void dk_dsb(void): dsb ish, before a memory-mapped write that another CPU acts on. */
    LEAF dk_dsb, "dsb ish"

/* void dk_write_tcr(ulong value): TCR_EL1; the caller flushes the TLB before relying on a changed field. */
    .global dk_write_tcr
    .type dk_write_tcr, @function
dk_write_tcr:
    msr tcr_el1, x0
    isb
    ret
    .size dk_write_tcr, . - dk_write_tcr

/* ulong dk_read_id_aa64mmfr0(void): ID_AA64MMFR0_EL1, for the ASID width (#29). */
    LEAF dk_read_id_aa64mmfr0, "mrs x0, id_aa64mmfr0_el1"

/* void dk_tlbi_asid(ulong asidField), void dk_tlbi_asid_everywhere(ulong asidField): every non-global entry
   tagged with the ASID in bits 63:48, on this CPU or on every CPU in the inner shareable domain (#29). At EL2
   with VHE (HCR_EL2.{E2H,TGE} = {1,1}) the EL1 forms reach the EL2&0 regime user code runs in. */
    .global dk_tlbi_asid
    .type dk_tlbi_asid, @function
dk_tlbi_asid:
    dsb nshst
    tlbi aside1, x0
    dsb nsh
    isb
    ret
    .size dk_tlbi_asid, . - dk_tlbi_asid

    .global dk_tlbi_asid_everywhere
    .type dk_tlbi_asid_everywhere, @function
dk_tlbi_asid_everywhere:
    dsb ishst
    tlbi aside1is, x0
    dsb ish
    isb
    ret
    .size dk_tlbi_asid_everywhere, . - dk_tlbi_asid_everywhere

/* ulong dk_read_tpidr_el0(void), void dk_write_tpidr_el0(ulong): the user TLS register (#29). */
    LEAF dk_read_tpidr_el0, "mrs x0, tpidr_el0"

    LEAF dk_write_tpidr_el0, "msr tpidr_el0, x0"
