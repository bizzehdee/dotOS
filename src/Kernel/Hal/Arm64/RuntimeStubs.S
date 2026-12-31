/*
 * Runtime helpers ILC calls with their own register contracts (dotnet/runtime v11.0.1,
 * runtime/arm64/WriteBarriers.S and nativeaot/Runtime/arm64/DispatchResolve.S); wiki page Runtime-helpers.
 */

#include "Macros.S"

    .text

/* RhpAssignRefArm64 and RhpCheckedAssignRefArm64: store the reference in x15 at the location in x14,
   which must be preserved; only x12 and x17 may be trashed. The kernel has no GC (plan D4), so the barrier
   is the store, with release ordering so another CPU never sees the reference before the object's
   contents (the runtime's barrier uses stlr for the same reason). */
    .global RhpAssignRefArm64
    .type RhpAssignRefArm64, @function
RhpAssignRefArm64:
    stlr x15, [x14]
    ret
    .size RhpAssignRefArm64, . - RhpAssignRefArm64

    .global RhpCheckedAssignRefArm64
    .type RhpCheckedAssignRefArm64, @function
RhpCheckedAssignRefArm64:
    stlr x15, [x14]
    ret
    .size RhpCheckedAssignRefArm64, . - RhpCheckedAssignRefArm64

/* RhpInterfaceDispatch: an interface call. `this` is in x0 and the call site's 16-byte dispatch cell
   { MethodTable, target } in x11. When the cell caches this object's type (load-acquire, pairing with
   the publisher's release), jump to its target; a null `this` faults on the first load. Otherwise save
   the argument registers (x0-x8, q0-q7) under a frame record, ask the resolver, restore and jump. */
    .global RhpInterfaceDispatch
    .type RhpInterfaceDispatch, @function
RhpInterfaceDispatch:
    ldr x12, [x0]
    ldar x13, [x11]
    cmp x13, x12
    b.ne 1f
    ldr x12, [x11, #8]
    br x12
1:
    SIGN_RETURN
    stp x29, x30, [sp, #-224]!
    mov x29, sp
    stp x0, x1, [sp, #16]
    stp x2, x3, [sp, #32]
    stp x4, x5, [sp, #48]
    stp x6, x7, [sp, #64]
    str x8, [sp, #80]
    stp q0, q1, [sp, #96]
    stp q2, q3, [sp, #128]
    stp q4, q5, [sp, #160]
    stp q6, q7, [sp, #192]
    mov x1, x11
    bl DkResolveInterfaceDispatch
    mov x16, x0
    ldp x0, x1, [sp, #16]
    ldp x2, x3, [sp, #32]
    ldp x4, x5, [sp, #48]
    ldp x6, x7, [sp, #64]
    ldr x8, [sp, #80]
    ldp q0, q1, [sp, #96]
    ldp q2, q3, [sp, #128]
    ldp q4, q5, [sp, #160]
    ldp q6, q7, [sp, #192]
    ldp x29, x30, [sp], #224
    CHECK_RETURN
    br x16
    .size RhpInterfaceDispatch, . - RhpInterfaceDispatch

/* void dk_dispatch_cell_publish(nint* cell, nint type, nint target): fill an empty cell once, the target
   first and then the type with release ordering. ARMv8.0 has no compare-and-swap, so exclusives. */
    .global dk_dispatch_cell_publish
    .type dk_dispatch_cell_publish, @function
dk_dispatch_cell_publish:
    add x3, x0, #8
1:
    ldaxr x4, [x3]
    cbnz x4, 2f
    stlxr w5, x2, [x3]
    cbnz w5, 1b
    stlr x1, [x0]
    ret
2:
    clrex
    ret
    .size dk_dispatch_cell_publish, . - dk_dispatch_cell_publish
