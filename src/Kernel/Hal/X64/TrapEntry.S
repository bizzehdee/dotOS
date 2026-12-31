/*
 * x64 trap entry for every vector: exceptions 0-31, and interrupts 32-255, which push no error code.
 * Each stub makes the stack look the same: a 0 where the CPU pushes no error code, then the vector. The
 * common path saves the general registers and CR2 to complete an X64TrapFrame, saves the FP/SIMD state
 * below it, and calls dk_trap_dispatch(frame). If that returns, it restores everything and returns to the
 * interrupted code with iretq.
 *
 * From user mode (#29) the GS base is the user's (0) and the kernel's per-CPU pointer waits in
 * IA32_KERNEL_GS_BASE, so the entry swaps them, and the exit swaps them back. Which side a trap came from
 * is the saved CS's privilege level, except for the three vectors on IST stacks (NMI, #DF, #MC): those can
 * arrive in the kernel between the exit's swapgs and its iretq, so they read the GS base itself, which is a
 * kernel address only when it is the kernel's. r12 remembers whether the entry swapped.
 *
 * On a CPU that Meltdown affects, a program runs on page tables with nothing of the kernel but what is in .entry.text, each
 * CPU's block (TrapTables.S), its CpuLocal and the IST stacks (#113). A trap from user mode then arrives on the small stack in the
 * CPU's block, loads the kernel's CR3 and moves its frame to the thread's kernel stack, and the exit goes the same way back. An IST
 * vector may find either CR3, so it loads the kernel's and puts back what it found, which r13 remembers (0: nothing to put back).
 */

#include "Macros.S"

    .equ FRAME_CS, 152              /* X64TrapFrame.Cs, from the frame's start (CR2) */
    .equ SYSCALL_VECTOR, 0x100      /* X64TrapFrame.Vector for a syscall (#28): no IDT vector has it */
    .equ USER_CODE, 0x23
    .equ USER_DATA, 0x1B
    .equ LOCAL_KERNEL_STACK_TOP, 24 /* CpuLocal.KernelStackTop */
    .equ LOCAL_USER_STACK, 32       /* CpuLocal.UserStackScratch */
    .equ LOCAL_KERNEL_CR3, 96       /* CpuLocal.Hal[0]: 0 unless programs have page tables without the kernel */
    .equ LOCAL_USER_CR3, 104        /* CpuLocal.Hal[1] */
    .equ LOCAL_ENTRY_STACK, 112     /* CpuLocal.Hal[2] */
    .equ MSR_GS_BASE, 0xC0000101
    .equ MSR_SPEC_CTRL, 0x48

    .section .entry.text, "ax", @progbits

    /* The vectors for which the CPU pushes an error code (SDM vol. 3, "Exception and Interrupt Reference"): #DF,
       #TS, #NP, #SS, #GP, #PF, #AC, #CP, #VC and #SX. Every other stub pushes a 0 in its place. */
    .macro TRAP_STUB vector
    .type dk_x64_trap_stub_\vector, @function
dk_x64_trap_stub_\vector:
    .if !((\vector == 8) || (\vector == 10) || (\vector == 11) || (\vector == 12) || (\vector == 13) || (\vector == 14) || (\vector == 17) || (\vector == 21) || (\vector == 29) || (\vector == 30))
    pushq $0
    .endif
    pushq $\vector
    .if (\vector == 2) || (\vector == 8) || (\vector == 18)
    jmp dk_x64_trap_ist
    .else
    jmp dk_x64_trap_common
    .endif
    .size dk_x64_trap_stub_\vector, . - dk_x64_trap_stub_\vector
    .endm

    /* The CPU pushes an error code for 8, 10-14, 17, 21, 29 and 30 (Intel SDM Vol. 3A, 6.13). */
    .irp vector, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,72,73,74,75,76,77,78,79,80,81,82,83,84,85,86,87,88,89,90,91,92,93,94,95,96,97,98,99,100,101,102,103,104,105,106,107,108,109,110,111,112,113,114,115,116,117,118,119,120,121,122,123,124,125,126,127,128,129,130,131,132,133,134,135,136,137,138,139,140,141,142,143,144,145,146,147,148,149,150,151,152,153,154,155,156,157,158,159,160,161,162,163,164,165,166,167,168,169,170,171,172,173,174,175,176,177,178,179,180,181,182,183,184,185,186,187,188,189,190,191,192,193,194,195,196,197,198,199,200,201,202,203,204,205,206,207,208,209,210,211,212,213,214,215,216,217,218,219,220,221,222,223,224,225,226,227,228,229,230,231,232,233,234,235,236,237,238,239,240,241,242,243,244,245,246,247,248,249,250,251,252,253,254,255
    TRAP_STUB \vector
    .endr

    /* Pushed in reverse order of X64TrapFrame's fields, so the frame starts at the final rsp. rbx keeps it (callee-saved) across
       the call, and the System V ABI requires DF clear at one. */
    .macro SAVE_REGISTERS
    WITH push, %rax, %rbx, %rcx, %rdx, %rsi, %rdi, %rbp, %r8, %r9, %r10, %r11, %r12, %r13, %r14, %r15
    mov %cr2, %rax
    push %rax
    mov %rsp, %rbx
    cld
    xor %r12d, %r12d
    xor %r13d, %r13d
    .endm

    /* NMI, #DF and #MC, on a stack of their own. */
    .type dk_x64_trap_ist, @function
dk_x64_trap_ist:
    SAVE_REGISTERS
    mov $MSR_GS_BASE, %ecx          /* is the GS base already the kernel's? */
    rdmsr
    test %edx, %edx
    js 1f
    swapgs
    mov $1, %r12d
    rdmsr
    test %edx, %edx
    js 1f
    swapgs                          /* neither is: the CPU has no CpuLocal yet */
    xor %r12d, %r12d
    jmp .Lentered
1:  mov %gs:LOCAL_KERNEL_CR3, %rax
    test %rax, %rax
    jz .Lspeculation
    mov %cr3, %r13
    mov %rax, %cr3
    jmp .Lspeculation
    .size dk_x64_trap_ist, . - dk_x64_trap_ist

    .type dk_x64_trap_common, @function
dk_x64_trap_common:
    testb $3, 24(%rsp)              /* from ring 3? The stack holds the vector, the error code, rip and cs */
    jz 1f
    swapgs
    cmpq $0, %gs:LOCAL_KERNEL_CR3
    je 1f
    mov %rax, %gs:LOCAL_USER_STACK  /* free here: only the syscall entry uses it, with interrupts masked */
    mov %gs:LOCAL_KERNEL_CR3, %rax
    mov %rax, %cr3
    mov %rsp, %rax
    mov %gs:LOCAL_KERNEL_STACK_TOP, %rsp
    .irp offset, 48,40,32,24,16,8,0
    pushq \offset(%rax)
    .endr
    mov %gs:LOCAL_USER_STACK, %rax
1:
dk_x64_trap_save:                   /* the syscall entry joins here, with GS and CR3 the kernel's */
    SAVE_REGISTERS
    testb $3, FRAME_CS(%rsp)
    jz .Lentered
    mov $1, %r12d

    /* Where IBRS has to be written again on each entry, so that what a program taught the branch predictors steers no branch of
       the kernel's (#113). No indirect branch may come before this. */
.Lspeculation:
    mov dk_x64_entry_speculation(%rip), %eax
    test %eax, %eax
    jz .Lentered
    mov $MSR_SPEC_CTRL, %ecx
    xor %edx, %edx
    wrmsr
.Lentered:
    /* User code can set RFLAGS.AC, which would let the kernel touch user pages despite SMAP; so can a trap
       inside a checked copy. The interrupted RFLAGS comes back with iretq. */
    testb $1, dk_x64_smap_on(%rip)
    jz 8f
    clac
8:

    /* C# code uses XMM registers and MXCSR anywhere, so the trap's own C# must not lose them. */
    mov dk_x64_xsave_bytes(%rip), %rcx
    test %rcx, %rcx
    jnz 1f
    sub $512, %rsp
    and $-16, %rsp
    fxsave64 (%rsp)
    jmp 2f
1:  sub %rcx, %rsp
    and $-64, %rsp
    /* XRSTOR faults on a header whose reserved bytes are not zero, and stack memory is not. */
    xor %eax, %eax
    .irp offset, 512,520,528,536,544,552,560,568
    mov %rax, \offset(%rsp)
    .endr
    mov $-1, %eax                   /* every component XCR0 enables */
    mov $-1, %edx
    xsave64 (%rsp)
2:  mov %rbx, %rdi
    call dk_trap_dispatch

    /* rbx: the frame, rsp: the FP/SIMD area below it, r12: whether to swap GS back. */
dk_x64_trap_restore:
    mov dk_x64_xsave_bytes(%rip), %rcx
    test %rcx, %rcx
    jnz 3f
    fxrstor64 (%rsp)
    jmp 4f
3:  mov $-1, %eax
    mov $-1, %edx
    xrstor64 (%rsp)
4:  test %r13, %r13
    jnz 14f
    test %r12, %r12
    jz 9f

    /* Back to user mode. From a syscall whose return address is canonical in the user half, sysretq; it loads
       rip from rcx and RFLAGS from r11, which the syscall ABI gives up, and the user's rsp is set just before
       it. Otherwise iretq: sysretq with a non-canonical rcx would fault in ring 0 on the user's stack. */
    cmpq $SYSCALL_VECTOR, 128(%rbx)
    jne 11f
    mov 144(%rbx), %rax             /* the saved rip */
    shr $47, %rax
    jnz 11f
    lea 8(%rbx), %rsp
    WITH pop, %r15, %r14, %r13, %r12, %r11, %r10, %r9, %r8, %rbp, %rdi, %rsi, %rdx, %rcx, %rbx, %rax
    mov 16(%rsp), %rcx              /* rip */
    mov 32(%rsp), %r11              /* RFLAGS */
    mov 40(%rsp), %rsp              /* the user's rsp: no stack use from here; NMI and #MC have IST stacks */
    cmpq $0, %gs:LOCAL_KERNEL_CR3
    je 12f
    mov %rsp, %gs:LOCAL_USER_STACK  /* rsp is the only register left to go through */
    mov %gs:LOCAL_USER_CR3, %rsp
    mov %rsp, %cr3
    mov %gs:LOCAL_USER_STACK, %rsp
12: swapgs
    sysretq

    /* An IST vector: its stack is in both page tables. */
14: mov %r13, %cr3
    test %r12, %r12
    jz 9f
    swapgs
    jmp 9f

11: cmpq $0, %gs:LOCAL_KERNEL_CR3
    je 13f
    lea 8(%rbx), %rsp
    WITH pop, %r15, %r14, %r13, %r12, %r11, %r10, %r9, %r8, %rbp, %rdi, %rsi, %rdx, %rcx, %rbx
    mov %rsp, %rax                  /* there: rax, the vector, the error code and what iretq takes */
    mov %gs:LOCAL_ENTRY_STACK, %rsp
    .irp offset, 56,48,40,32,24,0
    pushq \offset(%rax)
    .endr
    mov %gs:LOCAL_USER_CR3, %rax
    mov %rax, %cr3
    pop %rax
    swapgs
    iretq

13: swapgs
9:  lea 8(%rbx), %rsp               /* past CR2 */
    WITH pop, %r15, %r14, %r13, %r12, %r11, %r10, %r9, %r8, %rbp, %rdi, %rsi, %rdx, %rcx, %rbx, %rax
    add $16, %rsp                   /* the vector and the error code */
    iretq
    .size dk_x64_trap_common, . - dk_x64_trap_common

/* void dk_x64_enter_user(X64TrapFrame* frame, ulong destination): enters user mode for the first time (#29).
   The frame, built by the caller in its own stack frame, is copied to `destination`, at the top of the thread's
   kernel stack, where the caller's own frames may still lie: so the copy runs from the highest word down, as
   memmove does when the destination is above the source, and touches no stack until it is done. Below the frame
   goes an FP/SIMD area holding only the default control words (FCW 0x37F, MXCSR 0x1F80; an XSAVE header of zeros
   restores every other component to its initial state). Then the trap exit, which swaps GS to the user's.
   Interrupts must be masked. */
    .text
    .global dk_x64_enter_user
    .type dk_x64_enter_user, @function
dk_x64_enter_user:
    mov %rsi, %rbx                  /* the frame's final place */
    mov %rdi, %rsi
    mov %rbx, %rdi
    mov $23, %ecx                   /* sizeof(X64TrapFrame) / 8 */
    lea -8(%rsi,%rcx,8), %rsi
    lea -8(%rdi,%rcx,8), %rdi
    std
    rep movsq
    cld
    mov %rbx, %rsp
    mov dk_x64_xsave_bytes(%rip), %rcx
    test %rcx, %rcx
    jnz 1f
    mov $512, %rcx
1:  sub %rcx, %rsp
    and $-64, %rsp
    mov %rsp, %rdi                  /* zero the area: rep stosb with rcx bytes */
    xor %eax, %eax
    rep stosb
    movw $0x037F, (%rsp)
    movl $0x1F80, 24(%rsp)
    mov $1, %r12d
    xor %r13d, %r13d
    jmp dk_x64_trap_restore
    .size dk_x64_enter_user, . - dk_x64_enter_user

/* The syscall instruction's entry (#28), from IA32_LSTAR. The CPU put the user's rip in rcx and RFLAGS in r11,
   cleared what IA32_FMASK names (IF, TF, DF, AC, NT), and changed nothing else: rsp is still the user's and GS
   the user's. This makes the stack look like an interrupt's from ring 3 (SS, RSP, RFLAGS, CS, RIP, an error code
   of 0 and vector 0x100) on the thread's kernel stack and joins the common path, which saves the rest. */
    .section .entry.text
    .global dk_x64_syscall_entry
    .type dk_x64_syscall_entry, @function
dk_x64_syscall_entry:
    swapgs
    mov %rsp, %gs:LOCAL_USER_STACK
    cmpq $0, %gs:LOCAL_KERNEL_CR3
    je 1f
    mov %gs:LOCAL_KERNEL_CR3, %rsp
    mov %rsp, %cr3
1:  mov %gs:LOCAL_KERNEL_STACK_TOP, %rsp
    pushq $USER_DATA
    pushq %gs:LOCAL_USER_STACK
    push %r11
    pushq $USER_CODE
    push %rcx
    pushq $0
    pushq $SYSCALL_VECTOR
    jmp dk_x64_trap_save
    .size dk_x64_syscall_entry, . - dk_x64_syscall_entry

/* ulong dk_x64_syscall_entry_address(void) */
    .text
    .global dk_x64_syscall_entry_address
    .type dk_x64_syscall_entry_address, @function
dk_x64_syscall_entry_address:
    .cfi_startproc
    lea dk_x64_syscall_entry(%rip), %rax
    ret
    .cfi_endproc
    .size dk_x64_syscall_entry_address, . - dk_x64_syscall_entry_address

/* void dk_x64_use_smap(void): from now on the trap entry clears RFLAGS.AC (CLAC is undefined without SMAP). */
    .global dk_x64_use_smap
    .type dk_x64_use_smap, @function
dk_x64_use_smap:
    .cfi_startproc
    movb $1, dk_x64_smap_on(%rip)
    ret
    .cfi_endproc
    .size dk_x64_use_smap, . - dk_x64_use_smap

/* void dk_x64_use_xsave(ulong areaBytes): from now on, save FP/SIMD state with XSAVE in an area of
   areaBytes (CPUID leaf 0xD for the current XCR0). Called once, after XCR0 is written. */
    .global dk_x64_use_xsave
    .type dk_x64_use_xsave, @function
dk_x64_use_xsave:
    .cfi_startproc
    mov %rdi, dk_x64_xsave_bytes(%rip)
    ret
    .cfi_endproc
    .size dk_x64_use_xsave, . - dk_x64_use_xsave

/* void dk_x64_write_speculation_on_entry(uint value): what each entry from user mode writes to IA32_SPEC_CTRL; 0 for nothing. */
    LEAF_CFI dk_x64_write_speculation_on_entry, "mov %edi, dk_x64_entry_speculation(%rip)"

/* void dk_x64_separate_programs(bool hasBarrier): no branch that the last program ran steers one of the next (#113). The barrier
   (IBPB) where the CPU has it, and 32 calls that never return to fill the return stack, which not every barrier clears. */
    .global dk_x64_separate_programs
    .type dk_x64_separate_programs, @function
dk_x64_separate_programs:
    .cfi_startproc
    test %dil, %dil
    jz 1f
    mov $0x49, %ecx                 /* IA32_PRED_CMD, bit 0: IBPB */
    mov $1, %eax
    xor %edx, %edx
    wrmsr
1:  mov %rsp, %rdx
    .cfi_def_cfa_register %rdx
    mov $32, %ecx
2:  call 4f
3:  pause                           /* where a wrong guess ends up */
    lfence
    jmp 3b
4:  dec %ecx
    jnz 2b
    mov %rdx, %rsp
    .cfi_def_cfa_register %rsp
    ret
    .cfi_endproc
    .size dk_x64_separate_programs, . - dk_x64_separate_programs

    .data
    .balign 8
    /* 0 until XSAVE is on: FXSAVE needs only CR4.OSFXSR, which the entry stub sets before any trap. */
dk_x64_xsave_bytes:
    .quad 0
dk_x64_entry_speculation:
    .long 0
dk_x64_smap_on:
    .byte 0

    .section .rodata
    .balign 8
    .global dk_x64_trap_stubs
dk_x64_trap_stubs:
    .irp vector, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,72,73,74,75,76,77,78,79,80,81,82,83,84,85,86,87,88,89,90,91,92,93,94,95,96,97,98,99,100,101,102,103,104,105,106,107,108,109,110,111,112,113,114,115,116,117,118,119,120,121,122,123,124,125,126,127,128,129,130,131,132,133,134,135,136,137,138,139,140,141,142,143,144,145,146,147,148,149,150,151,152,153,154,155,156,157,158,159,160,161,162,163,164,165,166,167,168,169,170,171,172,173,174,175,176,177,178,179,180,181,182,183,184,185,186,187,188,189,190,191,192,193,194,195,196,197,198,199,200,201,202,203,204,205,206,207,208,209,210,211,212,213,214,215,216,217,218,219,220,221,222,223,224,225,226,227,228,229,230,231,232,233,234,235,236,237,238,239,240,241,242,243,244,245,246,247,248,249,250,251,252,253,254,255
    .quad dk_x64_trap_stub_\vector
    .endr
