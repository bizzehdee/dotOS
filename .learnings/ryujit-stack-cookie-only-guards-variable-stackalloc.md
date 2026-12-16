# RyuJIT's stack cookie guards only variable-length stackalloc

Established: 2026-12-16

With ILC 11.0.1, RyuJIT checks `__security_cookie` only in functions with a `stackalloc` whose length
is not a small constant. A struct local with a `fixed` buffer, and a constant `stackalloc` such as
`stackalloc int[16]`, get no cookie and no check, so an overrun of them reaches the return address
unchecked. The guarded frame stores the cookie above the locals (`-0x18(%rbp)` in the
stack-overrun scenario on x64), and calls `RhpFallbackFailFast` on a mismatch before restoring
registers and returning.

**Evidence:** the stack-overrun scenario on 2026-12-16. Overrunning a fixed buffer jumped to
`0xa5a5…` on x64 and riscv64, and the disassembly had no cookie reference; with
`stackalloc byte[length]`, a check appeared and the overrun panicked `fail-fast` on all three
architectures. No kernel function referenced `__security_cookie` before that scenario.

**Apply:** do not count on the cookie for fixed buffers or small constant stackallocs; bound every
index into them. A test that must exercise the cookie needs a length known only at run time.
