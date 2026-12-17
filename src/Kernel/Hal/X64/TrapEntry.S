/*
 * x64 trap entry for every vector: exceptions 0-31, and interrupts 32-255, which push no error code.
 * Each stub makes the stack look the same: a 0 where the CPU pushes no error code, then the vector. The common path saves the general registers and CR2 to
 * complete an X64TrapFrame, saves the FP/SIMD state below it, and calls dk_trap_dispatch(frame). If
 * that returns, it restores everything and returns to the interrupted code with iretq.
 */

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

    mov dk_x64_xsave_bytes(%rip), %rcx
    test %rcx, %rcx
    jnz 3f
    fxrstor64 (%rsp)
    jmp 4f
3:  mov $-1, %eax
    mov $-1, %edx
    xrstor64 (%rsp)
4:  lea 8(%rbx), %rsp               /* past CR2 */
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

    .section .rodata
    .balign 8
    .global dk_x64_trap_stubs
dk_x64_trap_stubs:
    .irp vector, 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,41,42,43,44,45,46,47,48,49,50,51,52,53,54,55,56,57,58,59,60,61,62,63,64,65,66,67,68,69,70,71,72,73,74,75,76,77,78,79,80,81,82,83,84,85,86,87,88,89,90,91,92,93,94,95,96,97,98,99,100,101,102,103,104,105,106,107,108,109,110,111,112,113,114,115,116,117,118,119,120,121,122,123,124,125,126,127,128,129,130,131,132,133,134,135,136,137,138,139,140,141,142,143,144,145,146,147,148,149,150,151,152,153,154,155,156,157,158,159,160,161,162,163,164,165,166,167,168,169,170,171,172,173,174,175,176,177,178,179,180,181,182,183,184,185,186,187,188,189,190,191,192,193,194,195,196,197,198,199,200,201,202,203,204,205,206,207,208,209,210,211,212,213,214,215,216,217,218,219,220,221,222,223,224,225,226,227,228,229,230,231,232,233,234,235,236,237,238,239,240,241,242,243,244,245,246,247,248,249,250,251,252,253,254,255
    .quad dk_x64_trap_stub_\vector
    .endr
