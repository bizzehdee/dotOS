# Which frames a fail-fast backtrace shows

Established: 2026-12-16. Changed 2027-01-01 (#120): a failed check calls `dk_fail` (`FailFast.Because`) now, which has a frame of its own, as it
chooses the reason first. `FailFast.Now` and the stack cookie's check still end in `RhpFallbackFailFast` as below. ILC still inlines the throw helper.

In ILC 11.0.0 output, a failed bounds check does not leave a frame for the throw helper or for
`RhpFallbackFailFast`:

- The bounds check calls `RhpFallbackFailFast` directly (`String__get_Item`:
  `cmpl 0x8(%rbx),%r15d; jb …; callq RhpFallbackFailFast`). The `ThrowHelpers` method is inlined.
- `RhpFallbackFailFast` (`FailFast.Fail`) ends in a tail jump to `Panic.Now`: x64
  `leaq <string>,%rdi; jmp Panic__Now`, arm64 `ldp x29, x30, [sp], #0x10; b Panic__Now`.

So the backtrace reads `Panic__Now`, then the failing check (`String__get_Item`), then its callers.
Neither the x64 CFI unwinder nor the arm64 frame-record walk can recover a frame the code never
built.

**Evidence:** `llvm-objdump -d --disassemble-symbols=RhpFallbackFailFast,String__get_Item` on both
kernels, and the `fail-fast` scenario's panic on both architectures.

**Apply:** a test or tool that expects a frame must not expect one whose last act is a call in tail
position. If a frame has to appear, mark its method `[MethodImpl(MethodImplOptions.NoInlining)]` and
make the call not the last thing it does. `PanicTests` encodes the current shape.
