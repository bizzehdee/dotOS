# Calls through function pointers and the helpers ILC demands

Established: 2026-12-16

What ILC 11.0.0 emits for a call through a C# function pointer, in a kernel with no GC runtime:

- `delegate* unmanaged<…>`: wrapped in a GC transition, so the link needs `RhpPInvoke` and
  `RhpPInvokeReturn`.
- `delegate* unmanaged[SuppressGCTransition]<…>` (with `CallConvSuppressGCTransition` added to the
  corlib): no transition, but a GC poll instead, needing `RhpGcPoll` and `RhpTrapThreads`.
- `delegate*<…>` (managed): a plain indirect call, behind a test of bit 1 for NativeAOT's fat
  function pointers (`testb $0x2; je; …; callq *%rbx`). No helper at all.

**Evidence:** building `Core/Boot/TestScenario.cs` each way on 2026-12-16; the undefined symbols
are lld's, and the managed form was read in `llvm-objdump -d out/x64/kernel.elf`.

**Apply:** until M3 decides what GC transitions mean in the kernel, call raw code addresses through
a managed function pointer, and only addresses with bit 1 clear (any instruction-aligned address on
arm64; on x64 an address with bit 1 set would be taken for a fat pointer and dereferenced).
