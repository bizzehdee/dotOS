/*
 * Runtime helpers ILC calls with their own register contracts (dotnet/runtime v11.0.1,
 * runtime/amd64/WriteBarriers.S and nativeaot/Runtime/amd64/DispatchResolve.S); docs/toolchain.md,
 * "Runtime helpers". Every routine carries CFI for the panic's unwinder.
 */

    .text

/* RhpAssignRef and RhpCheckedAssignRef: store the reference in rsi at the location in rdi. The kernel
   has no GC (plan D4), so the barrier is the store; x64 keeps stores in order, so another CPU never sees
   the reference before the object's contents. */
    .global RhpAssignRef
    .type RhpAssignRef, @function
RhpAssignRef:
    .cfi_startproc
    mov %rsi, (%rdi)
    ret
    .cfi_endproc
    .size RhpAssignRef, . - RhpAssignRef

    .global RhpCheckedAssignRef
    .type RhpCheckedAssignRef, @function
RhpCheckedAssignRef:
    .cfi_startproc
    mov %rsi, (%rdi)
    ret
    .cfi_endproc
    .size RhpCheckedAssignRef, . - RhpCheckedAssignRef

/* RhpInterfaceDispatch: an interface call. `this` is in rdi and the call site's 16-byte dispatch cell
   { MethodTable, target } in r11. When the cell caches this object's type, jump to its target (a null
   `this` faults on the first load). Otherwise save the argument registers, ask the resolver for the
   target (which caches it in an empty cell), restore them and jump. */
    .global RhpInterfaceDispatch
    .type RhpInterfaceDispatch, @function
RhpInterfaceDispatch:
    .cfi_startproc
    mov (%rdi), %r10
    cmp %r10, (%r11)
    jne 1f
    jmp *8(%r11)
1:
    push %rbp
    .cfi_adjust_cfa_offset 8
    .cfi_offset %rbp, -16
    mov %rsp, %rbp
    .cfi_def_cfa_register %rbp
    sub $176, %rsp
    mov %rdi, 0(%rsp)
    mov %rsi, 8(%rsp)
    mov %rdx, 16(%rsp)
    mov %rcx, 24(%rsp)
    mov %r8, 32(%rsp)
    mov %r9, 40(%rsp)
    movdqu %xmm0, 48(%rsp)
    movdqu %xmm1, 64(%rsp)
    movdqu %xmm2, 80(%rsp)
    movdqu %xmm3, 96(%rsp)
    movdqu %xmm4, 112(%rsp)
    movdqu %xmm5, 128(%rsp)
    movdqu %xmm6, 144(%rsp)
    movdqu %xmm7, 160(%rsp)
    mov %r11, %rsi
    call DkResolveInterfaceDispatch
    mov %rax, %r11
    mov 0(%rsp), %rdi
    mov 8(%rsp), %rsi
    mov 16(%rsp), %rdx
    mov 24(%rsp), %rcx
    mov 32(%rsp), %r8
    mov 40(%rsp), %r9
    movdqu 48(%rsp), %xmm0
    movdqu 64(%rsp), %xmm1
    movdqu 80(%rsp), %xmm2
    movdqu 96(%rsp), %xmm3
    movdqu 112(%rsp), %xmm4
    movdqu 128(%rsp), %xmm5
    movdqu 144(%rsp), %xmm6
    movdqu 160(%rsp), %xmm7
    mov %rbp, %rsp
    pop %rbp
    .cfi_def_cfa %rsp, 8
    jmp *%r11
    .cfi_endproc
    .size RhpInterfaceDispatch, . - RhpInterfaceDispatch

/* void dk_dispatch_cell_publish(nint* cell, nint type, nint target): fill an empty cell once, the target
   first and then the type, so a reader that sees the type also sees its target. A cell that already holds
   a target is left alone. */
    .global dk_dispatch_cell_publish
    .type dk_dispatch_cell_publish, @function
dk_dispatch_cell_publish:
    .cfi_startproc
    xor %eax, %eax
    lock cmpxchg %rdx, 8(%rdi)
    jne 1f
    mov %rsi, (%rdi)
1:
    ret
    .cfi_endproc
    .size dk_dispatch_cell_publish, . - dk_dispatch_cell_publish
