# ILCompiler's package has no riscv64 JIT; the source builds one with three CMake flags

Established: 2026-12-16

`runtime.linux-x64.Microsoft.DotNet.ILCompiler` 11.0.0 and 11.0.1 accept `--targetarch:riscv64` but
ship no `libclrjit_unix_riscv64_x64.so`; their cross-JITs cover x64, arm64, arm, x86 and wasm only.
`dotnet/runtime`'s `src/coreclr/jit/CMakeLists.txt` builds the riscv64 (and loongarch64) cross-JIT
only when `CLR_CMAKE_BUILD_COMMUNITY_ALTJITS` is 1.

Building it with `src/coreclr/build-runtime.sh -x64 -release -component alljits` from a plain
checkout fails on a stock Ubuntu host in two places that have nothing to do with the JIT:
- `Unable to locate ninja!`: pass `-ninja false` to build with make.
- CMake stops for `libkrb5-dev` (the single-file host) and then for `liblttng-ust-dev` (event
  tracing): pass `-DCLR_CROSS_COMPONENTS_BUILD=1` and `-DFEATURE_EVENTSOURCE_XPLAT=0`.

A sparse checkout of `eng`, `src/coreclr` and `src/native` is enough.

**Evidence:** trial builds at `v11.0.0` and `v11.0.1` on 2026-12-16. With all three flags, the
x64 cross-JIT from the same build compiled the kernel to `__managedcode` bytes identical to the
packaged JIT's, at both versions.

**Apply:** `build/lib/clrjit.sh` encodes this. After an ILCompiler bump, check that the
community-JIT block in the new tag's `jit/CMakeLists.txt` still exists before pinning the tag in
`build/clrjit.env`.
