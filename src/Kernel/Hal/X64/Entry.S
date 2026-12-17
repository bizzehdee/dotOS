/*
 * x64 kernel entry. Limine (base revision 6) jumps here in long mode on its own stack, with interrupts
 * off and SSE disabled. .NET code uses SSE, so it is enabled before any C# runs, and the stub moves
 * onto the kernel's own stack. kmain(requests, image layout) does the rest.
 */

    .text
    .global _start
    .type _start, @function
_start:
    .cfi_startproc
    .cfi_undefined %rip             /* the outermost frame: a backtrace ends here */
    /* CR0: clear EM (bit 2) so SSE instructions do not fault; set MP (bit 1). */
    mov %cr0, %rax
    and $~(1 << 2), %rax
    or $(1 << 1), %rax
    mov %rax, %cr0
    /* CR4: OSFXSR (bit 9) enables SSE; OSXMMEXCPT (bit 10) reports SIMD faults as #XM. */
    mov %cr4, %rax
    or $((1 << 9) | (1 << 10)), %rax
    mov %rax, %cr4

    /* Move onto the kernel's own stack (Hal/Common/BootStack.S): Limine's is reclaimable memory.
       Its top is 16-byte aligned, as System V requires at a call; rbp = 0 ends every backtrace. */
    lea dk_boot_stack_top(%rip), %rsp
    xor %ebp, %ebp
    lea dk_limine_requests(%rip), %rdi
    lea dk_image_layout(%rip), %rsi
    call kmain

    /* kmain does not return; if it does, stop here. */
1:  cli
    hlt
    jmp 1b
    .cfi_endproc
    .size _start, . - _start

/*
 * Where Limine sends each other CPU once the kernel writes its goto_address (#24): rdi = its
 * limine_mp_info, on a Limine stack, with Limine's page tables and SSE disabled, as _start began. SSE goes
 * on as in _start, then dk_ap_main(CpuLocal*) runs, which moves onto the kernel's tables and a stack of
 * its own and never returns. extra_argument (offset 24) holds the CpuLocal.
 */
    .global dk_ap_entry
    .type dk_ap_entry, @function
dk_ap_entry:
    .cfi_startproc
    .cfi_undefined %rip
    mov %cr0, %rax
    and $~(1 << 2), %rax
    or $(1 << 1), %rax
    mov %rax, %cr0
    mov %cr4, %rax
    or $((1 << 9) | (1 << 10)), %rax
    mov %rax, %cr4
    mov 24(%rdi), %rdi
    and $-16, %rsp
    xor %ebp, %ebp
    call dk_ap_main
1:  cli
    hlt
    jmp 1b
    .cfi_endproc
    .size dk_ap_entry, . - dk_ap_entry
