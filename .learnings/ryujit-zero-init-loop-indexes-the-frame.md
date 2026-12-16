# RyuJIT zeroes a large frame with an indexed loop

Established: 2026-12-16

When a method has enough locals that need zeroing (in the kernel, `EhFrame.TryFind`, with its
`FrameDescription` out-parameter and record locals), ILC 11.0.0's x64 prologue zeroes them with a loop
through an index register instead of single stores:

```
movabsq $-0x60, %rax
movaps  %xmm8, -0x20(%rbp,%rax)
movaps  %xmm8, -0x10(%rbp,%rax)
movaps  %xmm8, (%rax,%rbp)
addq    $0x30, %rax
jne     <first movaps>
```

The counter starts negative and counts up to exactly zero, so every store stays inside the frame. The
red-zone checker had rejected every indexed stack operand. It now recognises this exact shape in a
function's prologue (before any branch), bounds each store at `%rbp + disp - N`, and checks that as it
would check any `%rbp` offset. Any other indexed stack access still fails. llvm-objdump also prints
the operand as `(%rax,%rbp)`, with the frame pointer as the index, so the checker treats a stack
register in either position as a stack access.

**Evidence:** `RedZoneTests` failing on `out/x64/obj/kernel.o` after #11 added the DWARF code, then
`llvm-objdump -d --disassemble-symbols=DotKernel_Kernel_DotKernel_Hal_Dwarf_EhFrame__TryFind`.

**Apply:** when `RedZoneTests` reports an indexed operand after an ILC upgrade or a new large method,
read the disassembly before widening the checker; only a shape whose bounds can be proven belongs in it.
