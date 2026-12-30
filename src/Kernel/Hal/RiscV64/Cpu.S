/*
 * riscv64 instructions the C# HAL calls through [RuntimeImport]. LP64D calling convention.
 * Routines that can trap (unimp) build a frame record in RyuJIT's layout, so the panic's frame-record
 * walk (wiki page Traps-and-panics) names their caller: s0 points at { caller's s0, return address }.
 */

    .equ SSTATUS_SIE, (1 << 1)

#include "Macros.S"

    .text

/* void dk_sstatus_set(ulong bits), void dk_sstatus_clear(ulong bits), ulong dk_sstatus_read(void) */
    LEAF dk_sstatus_set, "csrs sstatus, a0"

    LEAF dk_sstatus_clear, "csrc sstatus, a0"

    LEAF dk_sstatus_read, "csrr a0, sstatus"

/* ulong dk_satp_read(void) */
    LEAF dk_satp_read, "csrr a0, satp"

/* void dk_set_trap_vector(void): stvec = dk_riscv64_trap_entry, direct mode. */
    .global dk_set_trap_vector
    .type dk_set_trap_vector, @function
dk_set_trap_vector:
    lla t0, dk_riscv64_trap_entry
    csrw stvec, t0
    ret
    .size dk_set_trap_vector, . - dk_set_trap_vector

/* long dk_sbi_call(ulong eid, ulong fid, ulong arg0, ulong arg1, ulong* value): an SBI call (SBI
   spec, "Binary Encoding"). Returns sbiret.error and stores sbiret.value through `value`. The callee
   preserves every register but a0 and a1, so t0 survives the ecall. */
    .global dk_sbi_call
    .type dk_sbi_call, @function
dk_sbi_call:
    mv a7, a0
    mv a6, a1
    mv a0, a2
    mv a1, a3
    mv t0, a4
    ecall
    sd a1, 0(t0)
    ret
    .size dk_sbi_call, . - dk_sbi_call

/* long dk_sbi_start_hart(ulong eid, ulong hart, ulong entry, ulong value): sbi_hart_start, function 0, which has three arguments. */
    .global dk_sbi_start_hart
    .type dk_sbi_start_hart, @function
dk_sbi_start_hart:
    mv a7, a0
    li a6, 0
    mv a0, a1
    mv a1, a2
    mv a2, a3
    ecall
    ret
    .size dk_sbi_start_hart, . - dk_sbi_start_hart

/* void dk_invalid_instruction(void): unimp, an encoding the ISA defines as illegal forever. */
    .global dk_invalid_instruction
    .type dk_invalid_instruction, @function
dk_invalid_instruction:
    addi sp, sp, -16
    sd ra, 8(sp)
    sd s0, 0(sp)
    mv s0, sp
    unimp
    .size dk_invalid_instruction, . - dk_invalid_instruction

/* ulong dk_read_frame_pointer(void): s0, the caller's frame record. */
    LEAF dk_read_frame_pointer, "mv a0, s0"

/* void dk_halt_forever(void): supervisor interrupts off, then wait for interrupts forever. */
    .global dk_halt_forever
    .type dk_halt_forever, @function
dk_halt_forever:
    li t0, SSTATUS_SIE
    csrc sstatus, t0
1:  wfi
    j 1b
    .size dk_halt_forever, . - dk_halt_forever

/* void dk_switch_page_tables(ulong satp): satp = the value given (mode, ASID 0, root's page number),
   then sfence.vma with no arguments, which drops every TLB entry of this hart, global ones included.
   The fence before the write orders the table stores ahead of the walker. */
    .global dk_switch_page_tables
    .type dk_switch_page_tables, @function
dk_switch_page_tables:
    sfence.vma
    csrw satp, a0
    sfence.vma
    ret
    .size dk_switch_page_tables, . - dk_switch_page_tables

/* void dk_invalidate_page(ulong address): this hart's entries for one page, every address space. */
    LEAF dk_invalidate_page, "sfence.vma a0, zero"

/* ulong dk_read_seed(void): one read of the Zkr seed CSR (0x015), which must be accessed with a write
   (csrrw); a plain read is an illegal instruction. */
    LEAF dk_read_seed, "csrrw a0, 0x015, zero"

/* ulong dk_read_time(void): the time CSR (Zicntr), which firmware lets S-mode read. */
    LEAF dk_read_time, "rdtime a0"

/* void dk_interrupts_enable(void), void dk_interrupts_disable(void): sstatus.SIE. */
    LEAF dk_interrupts_enable, "csrsi sstatus, SSTATUS_SIE"

    LEAF dk_interrupts_disable, "csrci sstatus, SSTATUS_SIE"

/* uint dk_interrupts_save_disable(void): 1 if sstatus.SIE was set, then clears it. */
    .global dk_interrupts_save_disable
    .type dk_interrupts_save_disable, @function
dk_interrupts_save_disable:
    csrrci a0, sstatus, SSTATUS_SIE
    andi a0, a0, SSTATUS_SIE
    snez a0, a0
    ret
    .size dk_interrupts_save_disable, . - dk_interrupts_save_disable

/* uint dk_interrupts_enabled(void): 1 if sstatus.SIE is set. */
    .global dk_interrupts_enabled
    .type dk_interrupts_enabled, @function
dk_interrupts_enabled:
    csrr a0, sstatus
    andi a0, a0, SSTATUS_SIE
    snez a0, a0
    ret
    .size dk_interrupts_enabled, . - dk_interrupts_enabled

/* void dk_spin_wait_hint(void): Zihintpause's pause. It is encoded as fence w,0, a hint that every
   RV64 accepts, so it needs no feature check. */
    LEAF dk_spin_wait_hint, ".word 0x0100000f"

/* void dk_wait_for_interrupt(void): called with SIE clear. wfi wakes when an interrupt enabled in sie
   is pending, whatever SIE says, so none is lost; setting SIE then lets it be taken. */
    .global dk_wait_for_interrupt
    .type dk_wait_for_interrupt, @function
dk_wait_for_interrupt:
    wfi
    csrsi sstatus, SSTATUS_SIE
    csrci sstatus, SSTATUS_SIE
    ret
    .size dk_wait_for_interrupt, . - dk_wait_for_interrupt

/* void dk_sie_set(ulong bits): enables supervisor interrupt sources (sie: SSIE 1, STIE 5, SEIE 9). */
    LEAF dk_sie_set, "csrs sie, a0"

/* void dk_sie_clear(ulong bits): disables them. */
    LEAF dk_sie_clear, "csrc sie, a0"

/* void dk_write_stimecmp(ulong value): Sstc's stimecmp, CSR 0x14D. */
    LEAF dk_write_stimecmp, "csrw 0x14D, a0"

/*
 * The supervisor IMSIC's registers (AIA 1.0, "Indirect access to interrupt-file registers"), by CSR
 * number so the assembler needs no AIA support: siselect 0x150, sireg 0x151, stopei 0x15C.
 * void dk_imsic_write(ulong select, ulong value), void dk_imsic_set_bits(ulong select, ulong bits),
 * void dk_imsic_clear_bits(ulong select, ulong bits), ulong dk_imsic_claim(void).
 */
    .global dk_imsic_write
    .type dk_imsic_write, @function
dk_imsic_write:
    csrw 0x150, a0
    csrw 0x151, a1
    ret
    .size dk_imsic_write, . - dk_imsic_write

    .global dk_imsic_set_bits
    .type dk_imsic_set_bits, @function
dk_imsic_set_bits:
    csrw 0x150, a0
    csrs 0x151, a1
    ret
    .size dk_imsic_set_bits, . - dk_imsic_set_bits

    .global dk_imsic_clear_bits
    .type dk_imsic_clear_bits, @function
dk_imsic_clear_bits:
    csrw 0x150, a0
    csrc 0x151, a1
    ret
    .size dk_imsic_clear_bits, . - dk_imsic_clear_bits

/* Reads stopei and claims the identity it shows, in one instruction; 0 when nothing is pending. */
    LEAF dk_imsic_claim, "csrrw a0, 0x15C, zero"

/* Device registers: one access of exactly the width asked for, which the JIT can neither merge, split nor reorder.
   uint dk_mmio_read32(ulong address), void dk_mmio_write32(ulong address, uint value), and so on. They stay together: a
   fault in one of them, while firmware's code asked for the access (#63), is told by where it happened. */
    LEAF dk_mmio_read8, "lbu a0, 0(a0)"

    LEAF dk_mmio_read16, "lhu a0, 0(a0)"

    LEAF dk_mmio_read32, "lwu a0, 0(a0)"

    LEAF dk_mmio_read64, "ld a0, 0(a0)"

    LEAF dk_mmio_write8, "sb a1, 0(a0)"

    LEAF dk_mmio_write16, "sh a1, 0(a0)"

    LEAF dk_mmio_write32, "sw a1, 0(a0)"

    LEAF dk_mmio_write64, "sd a1, 0(a0)"
dk_mmio_stubs_end:

/* ulong dk_mmio_first(void), ulong dk_mmio_end(void): where the stubs above start and end. */
    LEAF dk_mmio_first, "lla a0, dk_mmio_read8"

    LEAF dk_mmio_end, "lla a0, dk_mmio_stubs_end"

/* ulong dk_ap_entry_address(void): where Limine sends the other harts (Entry.S). */
    LEAF dk_ap_entry_address, "lla a0, dk_ap_entry"

/* void dk_set_cpu_local(CpuLocal*), CpuLocal* dk_cpu_local(void): tp, which compiled code never changes
   (psABI: "unallocatable") and the trap return leaves alone. */
    LEAF dk_set_cpu_local, "mv tp, a0"

    LEAF dk_cpu_local, "mv a0, tp"

/* void dk_sip_clear(ulong bits): clears writable pending bits in sip (SSIP, bit 1). */
    LEAF dk_sip_clear, "csrc sip, a0"

/* void dk_fence_io(void): orders every earlier memory and I/O access before every later one, so a store
   another hart will read is visible before the device write (or SBI call) that tells it to look. */
    LEAF dk_fence_io, "fence iorw, iorw"

/* void dk_fence_i(void): this hart's instruction fetches see every store it can see (#116); other harts need their own. */
    LEAF dk_fence_i, "fence.i"

/* void dk_satp_write(ulong value): satp, nothing else; the caller fences as it needs (#29). */
    LEAF dk_satp_write, "csrw satp, a0"

/* void dk_fence_all(void): sfence.vma with no arguments: every entry of this hart, global ones included. */
    LEAF dk_fence_all, "sfence.vma"

/* void dk_fence_asid(ulong asid): this hart's non-global entries tagged with the ASID, and orders earlier page-table
   stores ahead of later walks. rs2 must name a register even for ASID 0: x0 there would mean every ASID. */
    .global dk_fence_asid
    .type dk_fence_asid, @function
dk_fence_asid:
    mv t0, a0
    sfence.vma zero, t0
    ret
    .size dk_fence_asid, . - dk_fence_asid
