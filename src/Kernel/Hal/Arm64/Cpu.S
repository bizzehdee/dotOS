/* arm64 instructions the C# HAL calls through [RuntimeImport]. AAPCS64 calling convention.
   Routines that can trap (MMIO, udf) build a frame record first, so the panic's frame-record walk
   (docs/toolchain.md, "Panics") names their caller; the others are leaves that never fault. */

    .text

/* uint dk_mmio_read32(nuint address): one 32-bit device load, never merged or reordered by the JIT. */
    .global dk_mmio_read32
    .type dk_mmio_read32, @function
dk_mmio_read32:
    stp x29, x30, [sp, #-16]!
    mov x29, sp
    ldr w0, [x0]
    ldp x29, x30, [sp], #16
    ret
    .size dk_mmio_read32, . - dk_mmio_read32

/* void dk_mmio_write32(nuint address, uint value) */
    .global dk_mmio_write32
    .type dk_mmio_write32, @function
dk_mmio_write32:
    stp x29, x30, [sp, #-16]!
    mov x29, sp
    str w1, [x0]
    ldp x29, x30, [sp], #16
    ret
    .size dk_mmio_write32, . - dk_mmio_write32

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
    READ_SYSREG id_aa64pfr0, id_aa64pfr0_el1
    READ_SYSREG id_aa64pfr1, id_aa64pfr1_el1
    READ_SYSREG id_aa64isar0, id_aa64isar0_el1
    READ_SYSREG id_aa64isar1, id_aa64isar1_el1
    READ_SYSREG id_aa64mmfr1, id_aa64mmfr1_el1
    /* At EL2 with VHE, SCTLR_EL1 names SCTLR_EL2, which has the same WXN bit. */
    READ_SYSREG sctlr, sctlr_el1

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
    .global dk_enable_pan
    .type dk_enable_pan, @function
dk_enable_pan:
    msr pan, #1
    ret
    .size dk_enable_pan, . - dk_enable_pan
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
    .global dk_read_frame_pointer
    .type dk_read_frame_pointer, @function
dk_read_frame_pointer:
    mov x0, x29
    ret
    .size dk_read_frame_pointer, . - dk_read_frame_pointer

/* ulong dk_read_ttbr1(void), ulong dk_read_tcr(void): the kernel half's root and its controls. */
    .global dk_read_ttbr1
    .type dk_read_ttbr1, @function
dk_read_ttbr1:
    mrs x0, ttbr1_el1
    ret
    .size dk_read_ttbr1, . - dk_read_ttbr1

    .global dk_read_tcr
    .type dk_read_tcr, @function
dk_read_tcr:
    mrs x0, tcr_el1
    ret
    .size dk_read_tcr, . - dk_read_tcr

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
    .global dk_read_mair
    .type dk_read_mair, @function
dk_read_mair:
    mrs x0, mair_el1
    ret
    .size dk_read_mair, . - dk_read_mair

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
    .global dk_interrupts_enable
    .type dk_interrupts_enable, @function
dk_interrupts_enable:
    msr daifclr, #2
    ret
    .size dk_interrupts_enable, . - dk_interrupts_enable

    .global dk_interrupts_disable
    .type dk_interrupts_disable, @function
dk_interrupts_disable:
    msr daifset, #2
    ret
    .size dk_interrupts_disable, . - dk_interrupts_disable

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
    .global dk_spin_wait_hint
    .type dk_spin_wait_hint, @function
dk_spin_wait_hint:
    yield
    ret
    .size dk_spin_wait_hint, . - dk_spin_wait_hint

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
    .global dk_read_mpidr
    .type dk_read_mpidr, @function
dk_read_mpidr:
    mrs x0, mpidr_el1
    ret
    .size dk_read_mpidr, . - dk_read_mpidr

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

    .global dk_gic_write_pmr
    .type dk_gic_write_pmr, @function
dk_gic_write_pmr:
    msr S3_0_C4_C6_0, x0            /* ICC_PMR_EL1 */
    ret
    .size dk_gic_write_pmr, . - dk_gic_write_pmr

    .global dk_gic_write_bpr1
    .type dk_gic_write_bpr1, @function
dk_gic_write_bpr1:
    msr S3_0_C12_C12_3, x0          /* ICC_BPR1_EL1 */
    ret
    .size dk_gic_write_bpr1, . - dk_gic_write_bpr1

    .global dk_gic_write_igrpen1
    .type dk_gic_write_igrpen1, @function
dk_gic_write_igrpen1:
    msr S3_0_C12_C12_7, x0          /* ICC_IGRPEN1_EL1 */
    isb
    ret
    .size dk_gic_write_igrpen1, . - dk_gic_write_igrpen1

    .global dk_gic_read_iar1
    .type dk_gic_read_iar1, @function
dk_gic_read_iar1:
    mrs x0, S3_0_C12_C12_0          /* ICC_IAR1_EL1 */
    ret
    .size dk_gic_read_iar1, . - dk_gic_read_iar1

    .global dk_gic_write_eoir1
    .type dk_gic_write_eoir1, @function
dk_gic_write_eoir1:
    msr S3_0_C12_C12_1, x0          /* ICC_EOIR1_EL1 */
    ret
    .size dk_gic_write_eoir1, . - dk_gic_write_eoir1

/* The EL1 virtual timer (at EL2 under VHE these names reach the EL2 virtual timer).
   ulong dk_read_cntfrq(void), void dk_write_cntv_ctl(ulong), void dk_write_cntv_cval(ulong) */
    .global dk_read_cntfrq
    .type dk_read_cntfrq, @function
dk_read_cntfrq:
    mrs x0, cntfrq_el0
    ret
    .size dk_read_cntfrq, . - dk_read_cntfrq

    .global dk_write_cntv_ctl
    .type dk_write_cntv_ctl, @function
dk_write_cntv_ctl:
    msr cntv_ctl_el0, x0
    isb
    ret
    .size dk_write_cntv_ctl, . - dk_write_cntv_ctl

    .global dk_write_cntv_cval
    .type dk_write_cntv_cval, @function
dk_write_cntv_cval:
    msr cntv_cval_el0, x0
    ret
    .size dk_write_cntv_cval, . - dk_write_cntv_cval

/* ulong dk_ap_entry_address(void): where Limine sends the other CPUs (Entry.S). */
    .global dk_ap_entry_address
    .type dk_ap_entry_address, @function
dk_ap_entry_address:
    adr x0, dk_ap_entry
    ret
    .size dk_ap_entry_address, . - dk_ap_entry_address

/* void dk_set_cpu_local(CpuLocal*), CpuLocal* dk_cpu_local(void): TPIDR_EL1. */
    .global dk_set_cpu_local
    .type dk_set_cpu_local, @function
dk_set_cpu_local:
    msr tpidr_el1, x0
    ret
    .size dk_set_cpu_local, . - dk_set_cpu_local

    .global dk_cpu_local
    .type dk_cpu_local, @function
dk_cpu_local:
    mrs x0, tpidr_el1
    ret
    .size dk_cpu_local, . - dk_cpu_local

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
    .global dk_read_ttbr0
    .type dk_read_ttbr0, @function
dk_read_ttbr0:
    mrs x0, ttbr0_el1
    ret
    .size dk_read_ttbr0, . - dk_read_ttbr0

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
    .global dk_dsb
    .type dk_dsb, @function
dk_dsb:
    dsb ish
    ret
    .size dk_dsb, . - dk_dsb

/* void dk_write_tcr(ulong value): TCR_EL1; the caller flushes the TLB before relying on a changed field. */
    .global dk_write_tcr
    .type dk_write_tcr, @function
dk_write_tcr:
    msr tcr_el1, x0
    isb
    ret
    .size dk_write_tcr, . - dk_write_tcr

/* ulong dk_read_id_aa64mmfr0(void): ID_AA64MMFR0_EL1, for the ASID width (#29). */
    .global dk_read_id_aa64mmfr0
    .type dk_read_id_aa64mmfr0, @function
dk_read_id_aa64mmfr0:
    mrs x0, id_aa64mmfr0_el1
    ret
    .size dk_read_id_aa64mmfr0, . - dk_read_id_aa64mmfr0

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
    .global dk_read_tpidr_el0
    .type dk_read_tpidr_el0, @function
dk_read_tpidr_el0:
    mrs x0, tpidr_el0
    ret
    .size dk_read_tpidr_el0, . - dk_read_tpidr_el0

    .global dk_write_tpidr_el0
    .type dk_write_tpidr_el0, @function
dk_write_tpidr_el0:
    msr tpidr_el0, x0
    ret
    .size dk_write_tpidr_el0, . - dk_write_tpidr_el0
