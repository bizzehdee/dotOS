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
 */

    .equ FRAME_CS, 152              /* X64TrapFrame.Cs, from the frame's start (CR2) */
    .equ SYSCALL_VECTOR, 0x100      /* X64TrapFrame.Vector for a syscall (#28): no IDT vector has it */
    .equ USER_CODE, 0x23
    .equ USER_DATA, 0x1B
    .equ LOCAL_KERNEL_STACK_TOP, 24 /* CpuLocal.KernelStackTop */
    .equ LOCAL_USER_STACK, 32       /* CpuLocal.UserStackScratch */
    .equ MSR_GS_BASE, 0xC0000101

    .text

    .macro TRAP_STUB vector, error_code
    .type dk_x64_trap_stub_\vector, @function
dk_x64_trap_stub_\vector:
    .if \error_code == 0
    pushq $0
    .endif
    pushq $\vector
    jmp dk_x64_trap_common
    .size dk_x64_trap_stub_\vector, . - dk_x64_trap_stub_\vector
    .endm

    /* The CPU pushes an error code for 8, 10-14, 17, 21, 29 and 30 (Intel SDM Vol. 3A, 6.13). */
    TRAP_STUB 0, 0
    TRAP_STUB 1, 0
    TRAP_STUB 2, 0
    TRAP_STUB 3, 0
    TRAP_STUB 4, 0
    TRAP_STUB 5, 0
    TRAP_STUB 6, 0
    TRAP_STUB 7, 0
    TRAP_STUB 8, 1
    TRAP_STUB 9, 0
    TRAP_STUB 10, 1
    TRAP_STUB 11, 1
    TRAP_STUB 12, 1
    TRAP_STUB 13, 1
    TRAP_STUB 14, 1
    TRAP_STUB 15, 0
    TRAP_STUB 16, 0
    TRAP_STUB 17, 1
    TRAP_STUB 18, 0
    TRAP_STUB 19, 0
    TRAP_STUB 20, 0
    TRAP_STUB 21, 1
    TRAP_STUB 22, 0
    TRAP_STUB 23, 0
    TRAP_STUB 24, 0
    TRAP_STUB 25, 0
    TRAP_STUB 26, 0
    TRAP_STUB 27, 0
    TRAP_STUB 28, 0
    TRAP_STUB 29, 1
    TRAP_STUB 30, 1
    TRAP_STUB 31, 0
    .irp vector, 32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,72,73,74,75,76,77,78,79,80,81,82,83,84,85,86,87,88,89,90,91,92,93,94,95,96,97,98,99,100,101,102,103,104,105,106,107,108,109,110,111,112,113,114,115,116,117,118,119,120,121,122,123,124,125,126,127,128,129,130,131,132,133,134,135,136,137,138,139,140,141,142,143,144,145,146,147,148,149,150,151,152,153,154,155,156,157,158,159,160,161,162,163,164,165,166,167,168,169,170,171,172,173,174,175,176,177,178,179,180,181,182,183,184,185,186,187,188,189,190,191,192,193,194,195,196,197,198,199,200,201,202,203,204,205,206,207,208,209,210,211,212,213,214,215,216,217,218,219,220,221,222,223,224,225,226,227,228,229,230,231,232,233,234,235,236,237,238,239,240,241,242,243,244,245,246,247,248,249,250,251,252,253,254,255
    TRAP_STUB \vector, 0
    .endr

    /* Pushed in reverse order of X64TrapFrame's fields, so the frame starts at the final rsp. */
    .type dk_x64_trap_common, @function
dk_x64_trap_common:
    push %rax
    push %rbx
    push %rcx
    push %rdx
    push %rsi
    push %rdi
    push %rbp
    push %r8
    push %r9
    push %r10
    push %r11
    push %r12
    push %r13
    push %r14
    push %r15
    mov %cr2, %rax
    push %rax
    mov %rsp, %rbx                  /* X64TrapFrame*, kept in rbx (callee-saved) across the call */
    cld                             /* the System V ABI requires DF clear at a call */

    xor %r12d, %r12d
    mov 128(%rsp), %rax             /* the vector */
    cmp $SYSCALL_VECTOR, %rax       /* the syscall stub swapped already */
    je 10f
    cmp $2, %rax
    je 5f
    cmp $8, %rax
    je 5f
    cmp $18, %rax
    je 5f
    testb $3, FRAME_CS(%rsp)        /* from ring 3? */
    jz 6f
    jmp 7f
5:  mov $MSR_GS_BASE, %ecx          /* IST vector: is the GS base already the kernel's? */
    rdmsr
    test %edx, %edx
    js 6f
7:  swapgs
10: mov $1, %r12d
6:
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
4:  test %r12, %r12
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
    pop %r15
    pop %r14
    pop %r13
    pop %r12
    pop %r11
    pop %r10
    pop %r9
    pop %r8
    pop %rbp
    pop %rdi
    pop %rsi
    pop %rdx
    pop %rcx
    pop %rbx
    pop %rax
    mov 16(%rsp), %rcx              /* rip */
    mov 32(%rsp), %r11              /* RFLAGS */
    mov 40(%rsp), %rsp              /* the user's rsp: no stack use from here; NMI and #MC have IST stacks */
    swapgs
    sysretq

11: swapgs
9:  lea 8(%rbx), %rsp               /* past CR2 */
    pop %r15
    pop %r14
    pop %r13
    pop %r12
    pop %r11
    pop %r10
    pop %r9
    pop %r8
    pop %rbp
    pop %rdi
    pop %rsi
    pop %rdx
    pop %rcx
    pop %rbx
    pop %rax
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
    jmp dk_x64_trap_restore
    .size dk_x64_enter_user, . - dk_x64_enter_user

/* The syscall instruction's entry (#28), from IA32_LSTAR. The CPU put the user's rip in rcx and RFLAGS in r11,
   cleared what IA32_FMASK names (IF, TF, DF, AC, NT), and changed nothing else: rsp is still the user's and GS
   the user's. This makes the stack look like an interrupt's from ring 3 (SS, RSP, RFLAGS, CS, RIP, an error code
   of 0 and vector 0x100) on the thread's kernel stack and joins the common path, which saves the rest. */
    .global dk_x64_syscall_entry
    .type dk_x64_syscall_entry, @function
dk_x64_syscall_entry:
    swapgs
    mov %rsp, %gs:LOCAL_USER_STACK
    mov %gs:LOCAL_KERNEL_STACK_TOP, %rsp
    pushq $USER_DATA
    pushq %gs:LOCAL_USER_STACK
    push %r11
    pushq $USER_CODE
    push %rcx
    pushq $0
    pushq $SYSCALL_VECTOR
    jmp dk_x64_trap_common
    .size dk_x64_syscall_entry, . - dk_x64_syscall_entry

/* ulong dk_x64_syscall_entry_address(void) */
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

    .data
    .balign 8
    /* 0 until XSAVE is on: FXSAVE needs only CR4.OSFXSR, which the entry stub sets before any trap. */
dk_x64_xsave_bytes:
    .quad 0
dk_x64_smap_on:
    .byte 0

    .section .rodata
    .balign 8
    .global dk_x64_trap_stubs
dk_x64_trap_stubs:
    .irp vector, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,72,73,74,75,76,77,78,79,80,81,82,83,84,85,86,87,88,89,90,91,92,93,94,95,96,97,98,99,100,101,102,103,104,105,106,107,108,109,110,111,112,113,114,115,116,117,118,119,120,121,122,123,124,125,126,127,128,129,130,131,132,133,134,135,136,137,138,139,140,141,142,143,144,145,146,147,148,149,150,151,152,153,154,155,156,157,158,159,160,161,162,163,164,165,166,167,168,169,170,171,172,173,174,175,176,177,178,179,180,181,182,183,184,185,186,187,188,189,190,191,192,193,194,195,196,197,198,199,200,201,202,203,204,205,206,207,208,209,210,211,212,213,214,215,216,217,218,219,220,221,222,223,224,225,226,227,228,229,230,231,232,233,234,235,236,237,238,239,240,241,242,243,244,245,246,247,248,249,250,251,252,253,254,255
    .quad dk_x64_trap_stub_\vector
    .endr
