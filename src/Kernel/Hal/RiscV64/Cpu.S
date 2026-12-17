/*
 * riscv64 instructions the C# HAL calls through [RuntimeImport]. LP64D calling convention.
 * Routines that can trap (unimp) build a frame record in RyuJIT's layout, so the panic's frame-record
 * walk (docs/toolchain.md, "Panics") names their caller: s0 points at { caller's s0, return address }.
 */

    .equ SSTATUS_SIE, (1 << 1)

    .text

/* void dk_sstatus_set(ulong bits), void dk_sstatus_clear(ulong bits), ulong dk_sstatus_read(void) */
    .global dk_sstatus_set
    .type dk_sstatus_set, @function
dk_sstatus_set:
    csrs sstatus, a0
    ret
    .size dk_sstatus_set, . - dk_sstatus_set

    .global dk_sstatus_clear
    .type dk_sstatus_clear, @function
dk_sstatus_clear:
    csrc sstatus, a0
    ret
    .size dk_sstatus_clear, . - dk_sstatus_clear

    .global dk_sstatus_read
    .type dk_sstatus_read, @function
dk_sstatus_read:
    csrr a0, sstatus
    ret
    .size dk_sstatus_read, . - dk_sstatus_read

/* ulong dk_satp_read(void) */
    .global dk_satp_read
    .type dk_satp_read, @function
dk_satp_read:
    csrr a0, satp
    ret
    .size dk_satp_read, . - dk_satp_read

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
    .global dk_read_frame_pointer
    .type dk_read_frame_pointer, @function
dk_read_frame_pointer:
    mv a0, s0
    ret
    .size dk_read_frame_pointer, . - dk_read_frame_pointer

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
    .global dk_invalidate_page
    .type dk_invalidate_page, @function
dk_invalidate_page:
    sfence.vma a0, zero
    ret
    .size dk_invalidate_page, . - dk_invalidate_page

/* ulong dk_read_seed(void): one read of the Zkr seed CSR (0x015), which must be accessed with a write
   (csrrw); a plain read is an illegal instruction. */
    .global dk_read_seed
    .type dk_read_seed, @function
dk_read_seed:
    csrrw a0, 0x015, zero
    ret
    .size dk_read_seed, . - dk_read_seed

/* ulong dk_read_time(void): the time CSR (Zicntr), which firmware lets S-mode read. */
    .global dk_read_time
    .type dk_read_time, @function
dk_read_time:
    rdtime a0
    ret
    .size dk_read_time, . - dk_read_time

/* void dk_interrupts_enable(void), void dk_interrupts_disable(void): sstatus.SIE. */
    .global dk_interrupts_enable
    .type dk_interrupts_enable, @function
dk_interrupts_enable:
    csrsi sstatus, SSTATUS_SIE
    ret
    .size dk_interrupts_enable, . - dk_interrupts_enable

    .global dk_interrupts_disable
    .type dk_interrupts_disable, @function
dk_interrupts_disable:
    csrci sstatus, SSTATUS_SIE
    ret
    .size dk_interrupts_disable, . - dk_interrupts_disable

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
