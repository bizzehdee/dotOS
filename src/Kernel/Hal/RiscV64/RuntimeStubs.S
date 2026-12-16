/*
 * Runtime helpers ILC calls with their own register contracts (dotnet/runtime v11.0.1,
 * runtime/riscv64/WriteBarriers.S and nativeaot/Runtime/riscv64/DispatchResolve.S); docs/toolchain.md,
 * "Runtime helpers".
 */

    .text

/* RhpAssignRefRiscV64 and RhpCheckedAssignRef: store the reference in t4 at the location in t3, which must
   be preserved; only t2 and t6 may be trashed. The kernel has no GC (plan D4), so the barrier is the store,
   after a full fence so another CPU never sees the reference before the object's contents (the runtime's
   barrier fences the same way). */
    .global RhpAssignRefRiscV64
    .type RhpAssignRefRiscV64, @function
RhpAssignRefRiscV64:
    fence rw, rw
    sd t4, 0(t3)
    ret
    .size RhpAssignRefRiscV64, . - RhpAssignRefRiscV64

    .global RhpCheckedAssignRef
    .type RhpCheckedAssignRef, @function
RhpCheckedAssignRef:
    fence rw, rw
    sd t4, 0(t3)
    ret
    .size RhpCheckedAssignRef, . - RhpCheckedAssignRef

/* RhpInterfaceDispatch: an interface call. `this` is in a0 and the call site's 16-byte dispatch cell
   { MethodTable, target } in t5. When the cell caches this object's type (the fence makes the load an
   acquire, pairing with the publisher's release), jump to its target; a null `this` faults on the first
   load. Otherwise save a0-a7 and fa0-fa7 under a frame record in RyuJIT's layout (s0 points at
   { caller's s0, ra }), ask the resolver, restore and jump. */
    .global RhpInterfaceDispatch
    .type RhpInterfaceDispatch, @function
RhpInterfaceDispatch:
    ld t0, 0(a0)
    ld t1, 0(t5)
    fence r, rw
    bne t0, t1, 1f
    ld t1, 8(t5)
    jr t1
1:
    addi sp, sp, -160
    sd s0, 0(sp)
    sd ra, 8(sp)
    mv s0, sp
    sd a0, 16(sp)
    sd a1, 24(sp)
    sd a2, 32(sp)
    sd a3, 40(sp)
    sd a4, 48(sp)
    sd a5, 56(sp)
    sd a6, 64(sp)
    sd a7, 72(sp)
    fsd fa0, 80(sp)
    fsd fa1, 88(sp)
    fsd fa2, 96(sp)
    fsd fa3, 104(sp)
    fsd fa4, 112(sp)
    fsd fa5, 120(sp)
    fsd fa6, 128(sp)
    fsd fa7, 136(sp)
    mv a1, t5
    call DkResolveInterfaceDispatch
    mv t1, a0
    ld a0, 16(sp)
    ld a1, 24(sp)
    ld a2, 32(sp)
    ld a3, 40(sp)
    ld a4, 48(sp)
    ld a5, 56(sp)
    ld a6, 64(sp)
    ld a7, 72(sp)
    fld fa0, 80(sp)
    fld fa1, 88(sp)
    fld fa2, 96(sp)
    fld fa3, 104(sp)
    fld fa4, 112(sp)
    fld fa5, 120(sp)
    fld fa6, 128(sp)
    fld fa7, 136(sp)
    ld ra, 8(sp)
    ld s0, 0(sp)
    addi sp, sp, 160
    jr t1
    .size RhpInterfaceDispatch, . - RhpInterfaceDispatch

/* void dk_dispatch_cell_publish(nint* cell, nint type, nint target): fill an empty cell once, the target
   first and then the type with release ordering. */
    .global dk_dispatch_cell_publish
    .type dk_dispatch_cell_publish, @function
dk_dispatch_cell_publish:
    addi t0, a0, 8
1:
    lr.d.aq t1, (t0)
    bnez t1, 2f
    sc.d.rl t2, a2, (t0)
    bnez t2, 1b
    fence rw, w
    sd a1, 0(a0)
2:
    ret
    .size dk_dispatch_cell_publish, . - dk_dispatch_cell_publish
