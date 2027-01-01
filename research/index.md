# Research index

External sources the project relies on. Each entry says what the source is, which version, where it came from and what was taken from it. Specifications and documentation are archived under `research/sources/` (or `research/local/` when their licence forbids redistribution); other projects' source code is linked at a pinned tag or commit and never copied.

## ILCompiler (NativeAOT) 11.0.0 source

- **What:** ILCompiler source files from `dotnet/runtime`, MIT licence.
- **Version:** tag `v11.0.0`, which matches the pinned ILCompiler package 11.0.0. Retrieved 2026-12-16.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.0/src/coreclr/tools`. Files: `aot/ILCompiler.Compiler/Compiler/JitHelper.cs`, `aot/ILCompiler.Compiler/Compiler/ILScanner.cs`, `Common/TypeSystem/IL/Stubs/UnsafeIntrinsics.cs`, `Common/TypeSystem/IL/NativeAotILProvider.cs`, `Common/Compiler/MethodExtensions.cs`, `aot/ILCompiler.RyuJit/JitInterface/CorInfoImpl.RyuJit.cs`, `aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/NodeFactory.cs`, `Common/TypeSystem/IL/Stubs/TypeSystemThrowingILEmitter.cs`, `aot/ILCompiler.Compiler/Compiler/DelegateCreationInfo.cs`, `Common/TypeSystem/IL/Stubs/DelegateThunks.cs`, `Common/TypeSystem/IL/Stubs/DelegateMethodILEmitter.cs`; and from the runtime library, `src/coreclr/nativeaot/System.Private.CoreLib/src/System/Delegate.cs` and `src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/CompilerHelpers/ThrowHelpers.cs`.

**Extract, for writing `DotOS.Corlib` and the kernel runtime helpers:**
- `ILScanner.Scan()` roots 12 helpers in every compilation, whether the code uses them or not: `System.Buffer.BulkMoveWithWriteBarrier`; `System.SpanHelpers.Memmove`, `Fill` and `ClearWithoutReferences`; and `System.Runtime.TypeCast` `CheckCastAny`, `CheckCastInterface`, `CheckCastClass`, `CheckCastClassSpecial`, `IsInstanceOfAny`, `IsInstanceOfInterface`, `IsInstanceOfClass` and `IsInstanceOfException`. A custom system module must define them all, or ILC stops with `Expected type '…' not found in module`.
- `JitHelper.GetEntryPoint()` maps each JIT helper either to a **native symbol** that the image must define (for example `RhpThrowEx`, `RhpNewFast`, `RhpAssignRef`, or on arm64 `RhpAssignRefArm64`, `RhpReversePInvoke`, `RhpFallbackFailFast`, `memset`, `fmod`), or to a **managed method** that ILC looks up by namespace, type and name in the system module (`ThrowHelpers.Throw*`, `RuntimeExports.RhBox`, `TypeCast.StelemRef`, `Math.DivInt64`, and others).
- `NativeAotILProvider` replaces the body of any `[Intrinsic]` method on a type named `System.Runtime.CompilerServices.Unsafe` with IL from `UnsafeIntrinsics`. It matches by type and method name, so a custom system module gets the real `Unsafe` code generation. Supported names include `As`, `AsRef`, `AsPointer`, `Add`, `AddByteOffset`, `AreSame`, `IsAddressLessThan`, `NullRef`, `IsNullRef`, `SizeOf`, `Read` and `Write`.
- `MethodExtensions` reads `System.Runtime.RuntimeImportAttribute` (symbol name = the last positional argument) and `System.Runtime.RuntimeExportAttribute` (the first positional argument, or the `EntryPoint` named argument). Both attributes must live in namespace `System.Runtime`.
- `CorInfoImpl.RyuJit.cs` sends every interface call to one native stub: `CORINFO_HELP_INTERFACEDISPATCH_FOR_SLOT` becomes `RhpInterfaceDispatch` (or `RhpInterfaceDispatchGuarded` when Control Flow Guard is on, which dotOS does not use). `CORINFO_HELP_INTERFACELOOKUP_FOR_SLOT` becomes `RhpResolveInterfaceMethodFast`. The generic virtual method lookup is `RhpDispatchResolve` (in `JitHelper.cs`).
- `NodeFactory.s_helperEntrypointNames` lists five managed helpers found by namespace, type and name: `System.Runtime.CompilerServices.ClassConstructorRunner` `CheckStaticClassConstructionReturnGCStaticBase`, `…NonGCStaticBase` and `…ThreadStaticBase`; and `Internal.Runtime.ThreadStatics` `GetThreadStaticBaseForType` and `GetInlinedThreadStaticBaseSlow`. A feature that needs them (a static constructor ILC cannot run at compile time, or `[ThreadStatic]`) fails to compile without them.
- Delegates: the NativeAOT `System.Delegate` declares `_helperObject`, `_target`, `_methodPtr` and `_extraFunctionPointerOrData`, in that order. ILC reads `_target` and `_methodPtr` by name in `DelegateMethodILEmitter` (the `Invoke` body), and the other two in `DelegateThunks`. `DelegateCreationInfo` names the constructor helpers ILC calls on `System.Delegate`: `InitializeOpenStaticThunk`, `InitializeClosedStaticThunk`, `InitializeClosedInstance`, `InitializeClosedInstanceSlow`, `InitializeClosedInstanceWithGVMResolution` and `InitializeClosedInstanceToInterface`. Their signatures are in `Delegate.cs`.
- `TypeSystemThrowingILEmitter` replaces the body of a method ILC cannot compile with a call to `Internal.Runtime.CompilerHelpers.ThrowHelpers` `ThrowTypeLoadException` (or `ThrowTypeLoadExceptionWithArgument`, `ThrowMissingFieldException`, `ThrowMissingMethodException`, `ThrowFileNotFoundException`, `ThrowInvalidProgramException[WithArgument]`, `ThrowBadImageFormatException`, `ThrowMarshalDirectiveException`). Each takes an `ExceptionStringID` first, then the strings that describe the failure. The runtime's signatures are in `ThrowHelpers.cs`, and ILC checks only the parameter count. With these present, ILC 11 still fails the build with `error IL1005` naming the type that failed to load; without them, the error names only the missing helper.

## dotnet/runtime 11.0.1: the JIT build rules

- **What:** two build files from `dotnet/runtime`, MIT licence.
- **Version:** tag `v11.0.1`, commit `ee358105ac01d75539f3b08a5afd8230664af4ff`, which matches the pinned ILCompiler 11.0.1. Retrieved 2026-12-16.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/jit/CMakeLists.txt` and `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/runtime.proj`; for the kernel heap `https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/nativeaot/Runtime/inc/MethodTable.h`, `…/Runtime/portable.cpp` and `…/Runtime/ObjectLayout.h`.

**Extract, for building the riscv64 JIT (`build/lib/clrjit.sh`, wiki page `Toolchain`):**
- On an x64 or arm64 host, `jit/CMakeLists.txt` builds the cross-JITs `clrjit_universal_arm64_<host>`, `clrjit_unix_x64_<host>`, `clrjit_win_x64_<host>` and others. `clrjit_unix_loongarch64_<host>` and `clrjit_unix_riscv64_<host>` are built only when `CLR_CMAKE_BUILD_COMMUNITY_ALTJITS` is 1. Microsoft's ILCompiler package ships the former set, not the community ones.
- `runtime.proj` maps the `clr.alljitscommunity` subset to `build-runtime.sh -component alljits -cmakeargs "-DCLR_CMAKE_BUILD_COMMUNITY_ALTJITS=1"`.
- Each cross-JIT is installed into the `alljits` component; with `CLR_CROSS_COMPONENTS_BUILD` the host JIT is not copied into `sharedFramework`, which is all that flag changes in the JIT's own build rules.

## RISC-V specifications: SBI, supervisor ISA, semihosting

- **What:** excerpts of three RISC-V International specifications, each with its repository's `LICENSE`:
  - SBI v3.0: `ext-base.adoc`, `ext-debug-console.adoc`, `binary-encoding.adoc`, for M4 `ext-time.adoc`, and for M5 `ext-ipi.adoc`, `ext-rfence.adoc` and `ext-hsm.adoc` (CC-BY-4.0);
  - the privileged architecture's supervisor chapter, `supervisor.adoc`, and for M4 `machine.adoc` (the `mstatus`.FS encoding and `menvcfg`.STCE), `sstc.adoc`, `csrs.adoc` (CSR numbers) and the two figures `sipreg-standard.edn` and `siereg-standard.edn` (CC-BY-4.0). The extra files come from the same release's `src/priv/` directory; `modules/priv/pages/` holds only links to them;
  - the semihosting binary interface, `binary-interface.adoc` (CC-BY-SA-4.0).
- **Version:** `riscv-non-isa/riscv-sbi-doc` tag `v3.0` (commit `c33ad9f4`); `riscv/riscv-isa-manual` release `riscv-isa-release-25d24b1-2026-12-15` (commit `25d24b1f`); `riscv-non-isa/riscv-semihosting` tag `1.0` (commit `fea5e3d3`). Retrieved 2026-12-16; the M4 and M5 files 2026-12-17.
- **Archived:** `research/sources/riscv-sbi-v3.0/`, `research/sources/riscv-privileged-25d24b1/`, `research/sources/riscv-semihosting-1.0/`
- **Origin:** `https://github.com/riscv-non-isa/riscv-sbi-doc/tree/v3.0/src`, `https://github.com/riscv/riscv-isa-manual/blob/riscv-isa-release-25d24b1-2026-12-15/modules/priv/pages/supervisor.adoc` (and `src/priv/machine.adoc`, `src/priv/sstc.adoc`, `src/priv/csrs.adoc`, `src/priv/images/bytefield/s{i,ie}preg-standard.edn` at the same release), `https://github.com/riscv-non-isa/riscv-semihosting/blob/1.0/src/binary-interface.adoc`.

**Extract, for the riscv64 HAL (`src/Kernel/Hal/RiscV64/`):**
- An SBI call puts the extension ID in `a7`, the function ID in `a6` and arguments in `a0`–`a5`, then `ecall`; it returns `sbiret { error in a0, value in a1 }`, and the callee preserves every other register.
- Base extension, EID `0x10`: FID 3 `sbi_probe_extension(eid)` returns 0 if absent; FIDs 4, 5 and 6 return `mvendorid`, `marchid` and `mimpid`, for which 0 is always legal.
- Debug Console extension, EID `0x4442434E` ("DBCN"): FID 2 `sbi_debug_console_write_byte(byte)` writes one byte, with no address to translate. It replaces the legacy console putchar, EID `0x01`.
- `sstatus` (SXLEN 64): SIE bit 1, SPIE 5, SPP 8, VS bits 9–10, FS bits 13–14, SUM bit 18, MXR bit 19. With SUM = 0, an S-mode access to a page U-mode can access faults.
- `scause`: top bit = interrupt. Exceptions: 0 instruction misaligned, 1 instruction access fault, 2 illegal instruction, 3 breakpoint, 4 load misaligned, 5 load access fault, 6 store/AMO misaligned, 7 store/AMO access fault, 8 and 9 environment call from U- and S-mode, 12 instruction page fault, 13 load page fault, 15 store/AMO page fault, 18 software check, 19 hardware error. Interrupts: 1 supervisor software, 5 supervisor timer, 9 supervisor external, 13 counter overflow.
- `satp`.MODE (bits 63–60): 8 = Sv39, 9 = Sv48, 10 = Sv57; PPN in bits 43–0. A PTE has V, R, W, X, U, G, A, D in bits 0–7 and the PPN from bit 10; R or X set makes a leaf; W without R is reserved; a superpage's PPN must be aligned to its size. The page-fault causes do not say whether the page was missing or the access forbidden.
- Semihosting: `slli x0, x0, 0x1f; ebreak; srai x0, x0, 7`, all 32-bit, with the operation in `a0` and its argument in `a1`; the sequence and its data must be mapped.

**Extract, for M4 interrupts and time on riscv64 (timer, trap stubs):**
- SBI Timer extension, EID `0x54494D45` ("TIME"), FID 0 `sbi_set_timer(uint64 stime_value)`: `stime_value` is an absolute `time` value. Setting a time in the future must clear the pending timer interrupt, whether or not it is masked; to stop timer interrupts, pass `(uint64)-1` or clear `sie`.STIE. It always returns `SBI_SUCCESS`. It replaces the legacy EID `0x00`.
- Sstc: CSR `stimecmp` is `0x14D` (64-bit on RV64; `stimecmph` `0x15D` is RV32 only). `sip`.STIP is pending whenever `time` ≥ `stimecmp` (unsigned), and stays pending until `stimecmp` is written with a value greater than `time`. A handler that advances `stimecmp` and returns at once may see one spurious timer interrupt, because STIP falls only eventually. S-mode may access `stimecmp` only when M-mode has set `menvcfg`.STCE; otherwise the access raises an illegal-instruction exception. Under Sstc an SBI `set_timer` call keeps working (the SEE uses `stimecmp` itself). The supervisor cannot read `menvcfg`; it learns of Sstc from the DT `riscv,isa-extensions` string `"sstc"` (see the Linux bindings entry).
- `sie` (`0x104`) and `sip` (`0x144`): SSIE/SSIP bit 1, STIE/STIP bit 5, SEIE/SEIP bit 9, LCOFIE/LCOFIP bit 13 (from the two figures). STIP and SEIP are read-only in `sip`; SSIP is writable. Every `sie`/`sip` bit is WARL, so software can find the implemented interrupts by writing ones to `sie` and reading it back.
- `scause` interrupt codes: 1 supervisor software, 5 supervisor timer, 9 supervisor external, 13 counter overflow (with the top bit set).
- `sstatus`.FS (bits 14:13) and `mstatus`.FS share this encoding: 0 Off, 1 Initial, 2 Clean, 3 Dirty. When FS is Off, any instruction that reads or writes FP state (f0–f31, `fcsr`) raises an illegal-instruction exception. A context save need only store the FP registers when FS is Dirty and may then set it to Clean; a restore loads them only when Clean and, when Initial, must set them to a constant (for example zero) "to avoid a security hole". FP instructions set FS to Dirty in any privilege mode. SD (bit 63 of `sstatus` on RV64) summarises whether FS, VS or XS is Dirty.
- `fcsr` is CSR `0x003` (`frm` `0x002`, `fflags` `0x001`); `time` is `0xC01`.

**Extract, for the kernel heap (`Core/Rt/MethodTable.cs`, `Core/Rt/Allocation.cs`):**
- `MethodTable` (`inc/MethodTable.h`) begins `uint32 m_uFlags` (its low 16 bits are the component size when bit 31, `HasComponentSizeFlag`, is set) and `uint32 m_uBaseSize`.
- `ObjectLayout.h`: an object reference points at the `MethodTable` pointer; the `ObjHeader` is at reference − 8 (`SYNC_BLOCK_SKEW`). `String::BaseSize` is `sizeof(ObjHeader) + offsetof(m_FirstChar) + ComponentSize`, so base sizes include the header.
- `portable.cpp`: `RhpNewFast(MethodTable*)` takes `BaseSize` bytes and sets the `MethodTable`; `RhpNewArrayFast(MethodTable*, intptr_t numElements)` takes `BaseSize + n × ComponentSize` rounded up to `sizeof(uintptr_t)` and sets the length (a `uint32` after the `MethodTable` pointer). A negative count is an error.

**Extract, for M5 SMP on riscv64 (task #24: starting harts, IPIs, TLB shootdown, per-CPU pointer):**
- **Hart list** (`binary-encoding.adoc`): every v0.2+ function that names harts takes `hart_mask` (a bit vector) and `hart_mask_base` (the hart ID of bit 0); hart h is bit `h − base`. At most XLEN harts per call, so more harts need several calls. `hart_mask_base = −1` means "ignore `hart_mask`, all available harts". `hart_mask_base` need not be a valid hart unless bit 0 is set. Any hart-mask function may return `SBI_ERR_INVALID_PARAM` (−3) when a hart in the mask is not enabled or not available to S-mode.
- **Error codes:** 0 SUCCESS, −1 FAILED, −2 NOT_SUPPORTED, −3 INVALID_PARAM, −4 DENIED, −5 INVALID_ADDRESS, −6 ALREADY_AVAILABLE, −7 ALREADY_STARTED, −8 ALREADY_STOPPED, −9 NO_SHMEM, −10 INVALID_STATE, −11 BAD_RANGE, −12 TIMEOUT, −13 IO, −14 DENIED_LOCKED.
- **IPI extension**, EID `0x735049` ("sPI"), FID 0 `sbi_send_ipi(hart_mask, hart_mask_base)`. The IPI arrives at each target as a **supervisor software interrupt** (`scause` interrupt 1, `sip`.SSIP bit 1). SSIP is writable in `sip`, so the receiver clears it itself (`csrc sip, 2`) before reading the request from memory. Replaces legacy EIDs `0x04` (and deprecates `0x03`).
- **RFENCE extension**, EID `0x52464E43` ("RFNC"): FID 0 `sbi_remote_fence_i(mask, base)`; FID 1 `sbi_remote_sfence_vma(mask, base, start_addr, size)`; FID 2 `sbi_remote_sfence_vma_asid(mask, base, start_addr, size, asid)`; FIDs 3–6 are the hypervisor fences (`hfence.gvma[_vmid]`, `hfence.vvma[_asid]`, `NOT_SUPPORTED` without the H extension). A range applies to the whole address space when `start_addr = size = 0` or `size = 2^XLEN − 1`. Errors: `INVALID_ADDRESS` for a bad range, `INVALID_PARAM` for a bad hart or ASID. The text only says success means "IPI was sent to all the targeted harts"; it does **not** say whether the call returns before or after the remote harts have executed the fence, so a kernel that must know the remote TLBs are clean (before reusing a freed frame) cannot rely on it from the spec alone (unverified either way). Replaces legacy EIDs `0x05`–`0x07`.
- **HSM extension**, EID `0x48534D` ("HSM"): FID 0 `sbi_hart_start(hartid, start_addr, opaque)`; FID 1 `sbi_hart_stop()` (call with S-mode interrupts disabled; does not return on success); FID 2 `sbi_hart_get_status(hartid)` → `value` = state; FID 3 `sbi_hart_suspend(type, resume_addr, opaque)`. States: 0 STARTED, 1 STOPPED, 2 START_PENDING, 3 STOP_PENDING, 4 SUSPENDED, 5 SUSPEND_PENDING, 6 RESUME_PENDING. A started hart begins in S-mode at the **physical** `start_addr` with `satp = 0` (MMU off), `sstatus.SIE = 0`, `a0 = hartid`, `a1 = opaque`, every other register undefined. `hart_start` may return before the hart runs; errors `INVALID_ADDRESS` (not physical / not executable under PMP), `INVALID_PARAM` (hart cannot be started in S-mode), `ALREADY_AVAILABLE` (−6, already started). `get_status` may be stale by the time it returns. Suspend types: `0x00000000` default retentive, `0x80000000` default non-retentive (resumes like `hart_start` at `resume_addr`), `0x10000000`–`0x7FFFFFFF` / `0x90000000`–`0xFFFFFFFF` platform-specific. dotOS gets its harts from Limine's MP feature (see the Limine entry), so HSM is needed only to stop a hart or to start one Limine did not.
- **SFENCE.VMA** (`supervisor.adoc`): orders and invalidates only the **local** hart's address-translation caches; the spec's own shootdown recipe is (1) a data fence so the PTE stores are globally visible, (2) an IPI, (3) SFENCE.VMA in the remote handler, (4) the remote signals completion. Operands: `rs1 = x0, rs2 = x0` all addresses and all ASIDs (including global mappings); `rs1 = x0, rs2 ≠ x0` all addresses of that ASID, global mappings excluded; `rs1 ≠ x0, rs2 = x0` leaf entries for that VA, all ASIDs; both non-zero: that VA and ASID, globals excluded. An invalid VA in `rs1` makes it a no-op (no exception). After changing a non-leaf PTE use `rs1 = x0`; after a leaf PTE use the VA; if any PTE on the path has G set, `rs2` must be `x0`. Raising permissions or making an invalid PTE valid may be fenced lazily (a spurious page fault then does the fence). ASIDs are hart-local. Changes to `sstatus`.SUM/MXR and `satp`.ASID take effect without SFENCE.VMA.
- **`sscratch`** (CSR `0x140`): SXLEN-bit, for supervisor use; "typically" holds the hart-local supervisor context pointer while user code runs, and a trap handler swaps it with a register (`csrrw`) to get a working register. It is the riscv64 per-CPU anchor for traps from U-mode; `tp` (psABI thread pointer) is the other candidate (see the RISC-V psABI entry).

## ILCompiler (NativeAOT) 7.0.0 source

- **What:** one ILCompiler source file from `dotnet/runtime`, MIT licence (the notice is kept in the file).
- **Version:** tag `v7.0.0`. Retrieved 2026-12-16.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/dotnet/runtime/blob/v7.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/InterfaceDispatchCellNode.cs`

**Extract, for comparing interface dispatch with .NET 11 (wiki page `Runtime-helpers`):**
- In ILC 7 each interface dispatch cell is initialised with a pointer to the native symbol `RhpInitialDynamicInterfaceDispatch`, and the call site calls through the cell. The runtime rewrites the cell to a cached resolver after the first call. ILC 11 has no such node: the call site calls `RhpInterfaceDispatch` directly and the cell is zero-filled `.bss` (see the 11.0.0 entry).

## MOOS kernel at commit 6dc9964

- **What:** an x64 hobby kernel written in C# with NativeAOT, public domain (Unlicense).
- **Version:** commit `6dc9964fb030b1c0b107c0a2da8b69bacb2716c2` of `nifanfa/MOOS`. It pins `Microsoft.DotNet.ILCompiler` `7.0.0-alpha.1.22074.1`. Retrieved 2026-12-16.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/nifanfa/MOOS/tree/6dc9964fb030b1c0b107c0a2da8b69bacb2716c2` (`Corlib/Internal/Runtime/CompilerHelpers/StartupCodeHelpers.cs`, `MOOS/MOOS.csproj`).

**Extract, for the runtime helpers task (M3, #17) and the comparison in wiki page `Toolchain`:**
- MOOS implements its native helpers in C# as `[RuntimeExport]` methods in one class: `RhpNewFast`, `RhpNewArray`, `RhpAssignRef`, `RhpByRefAssignRef`, `RhpCheckedAssignRef`, `RhpStelemRef`, `RhpReversePInvoke`/`Return` (and their `2`-suffixed variants), `RhpPInvoke`/`Return`, `RhpFallbackFailFast`, `memset`, `memcpy`, and Windows-only names such as `__imp_GetCurrentThreadId`. dotOS can follow the same pattern for helpers that need no special calling convention.
- MOOS exports no interface-dispatch symbol at all, neither `RhpInitialDynamicInterfaceDispatch` nor `RhpInterfaceDispatch`. Its kernel therefore cannot depend on interface calls that ILC does not devirtualise, so it is no guide for that helper.
- Not archived: `MichalStrehovsky/zerosharp`. The repository carries no licence, so its code cannot be redistributed here.

## Limine boot protocol specification

- **What:** `PROTOCOL.md` from the `limine-protocol` repository, 0BSD licence (`LICENSE` kept beside it).
- **Version:** commit `877c2d4c50e170575f8b8e7fbf7b8fa89b1dc157` (2026-11-14), the protocol Limine 12.11.3 implements. Retrieved 2026-12-16.
- **Archived:** `research/sources/limine-protocol-877c2d4/`
- **Origin:** `https://github.com/limine-bootloader/limine-protocol/blob/877c2d4c50e170575f8b8e7fbf7b8fa89b1dc157/PROTOCOL.md`

**Extract, for the entry stubs and `Hal/Common/Limine` (wiki page `Toolchain`):**
- Requests sit in the kernel image between a start marker (four quads) and an end marker (two quads). The base revision tag is three quads, `{0xf9562b2d5c95a6c8, 0x6a7b384944536bdc, <revision>}`. Limine sets the third quad to 0 when it supports the requested revision, and writes the revision it loaded with into the second.
- The executable command line request has id `{0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x4b161536e598651e, 0xb390ad4a2f1f303a}`; its response holds a revision and a pointer to a NUL-terminated string.
- From base revision 1, TTBR0 (aarch64) and the lower half are the kernel's. From base revision 3, the higher-half direct map covers only memory-map entries, so no MMIO is mapped.
- aarch64 entry: MMU on, 4 KiB granule, 4-level paging unless a paging-mode request says otherwise, EL1 or EL2 with VHE, interrupts masked, `CPACR_EL1 = 0`. `MAIR_EL1` Attr0 is write-back memory and Attr1 the framebuffer type; the other attributes are unused.
- Entry stack on every architecture: the top of a stack in bootloader-reclaimable memory, at least 64 KiB unless the Stack Size request asks for more. On x86-64 an invalid return address of 0 is pushed first.

**Extract, for M5 bringing up the other CPUs (task #24, MP feature):**
- Request id `{0xc7b1dd30df4c8b88, 0x0a82e883a194f07b, 0x95a67b819a1b857e, 0xa0b61b723b6a73e0}`; `struct limine_mp_request { u64 id[4] @0, u64 revision @32, response* @40, u64 flags @48 }`. Flags bit 0 (x86-64 only): enable x2APIC if possible. Without the request Limine does **not** start the APs; with it a response always exists, even on one CPU (only the BSP's entry). On x86-64, if firmware enabled x2APIC and bit 0 is clear, Limine tries to disable x2APIC and fails the boot if it cannot.
- **x86-64 response:** `{ u64 revision @0, u32 flags @8 (bit 0 = x2APIC enabled), u32 bsp_lapic_id @12, u64 cpu_count @16 (includes the BSP), limine_mp_info** cpus @24 }`; `limine_mp_info { u32 processor_id @0 (ACPI UID from the MADT), u32 lapic_id @4, u64 reserved @8, goto_address @16, u64 extra_argument @24 }`. MTRRs of APs are synchronised to the BSP's.
- **aarch64 response:** `{ revision @0, u64 flags @8 (always 0), u64 bsp_mpidr @16, cpu_count @24, cpus @32 }`; `limine_mp_info { u32 processor_id @0 (0 without ACPI), u32 reserved1 @4, u64 mpidr @8, u64 reserved @16, goto_address @24, u64 extra_argument @32 }`. `mpidr` and `bsp_mpidr` hold only the affinity fields (RES1, U and MT masked off).
- **riscv64 response:** `{ revision @0, u64 flags @8 (always 0), u64 bsp_hartid @16, cpu_count @24, cpus @32 }`; `limine_mp_info { u64 processor_id @0 (0 without ACPI), u64 hartid @8, u64 reserved @16, goto_address @24, u64 extra_argument @32 }`. The BSP hart ID comes from the EFI RISC-V boot protocol or SBI. (A separate BSP Hart ID request gives only `bsp_hartid` without starting APs.)
- **Releasing an AP:** initialise everything the AP must see, including `extra_argument`, then store the entry point to its `goto_address` with **release** (or stronger) semantics; the parked AP reads it with acquire semantics and jumps to it. `goto_address` is NULL for every CPU at handover and unused for the BSP. The AP enters with a pointer to its own `limine_mp_info` in the first argument register (RDI / X0 / a0), on a bootloader-provided stack sized by the Stack Size request (its location is not stated; the BSP's is bootloader-reclaimable memory, so switch to a kernel stack before reclaiming), and otherwise in the **same machine state as the BSP** (paging on with Limine's tables, interrupts masked; on arm64 possibly EL2 with VHE; on x86-64 base revision ≥ 5 the AP's local APIC is enabled with SVR `0x1FF`, TPR 0 and LVTs masked; base revision 6 has no TSS, LDT or IDT). `reserved` and `reserved1` are Limine's (the parked AP keeps its stack pointer there): never write them. Each AP must therefore load its own GDT/TSS/IDT (x64), VBAR/TPIDR/GIC CPU interface (arm64) or `stvec`/`sscratch` (riscv64) and switch to the kernel's page tables itself.

## Limine 12.11.3 configuration reference

- **What:** `CONFIG.md` from the Limine repository, BSD-2-Clause licence (`COPYING` kept beside it).
- **Version:** tag `v12.11.3`, matching the pinned binary release. Retrieved 2026-12-16.
- **Archived:** `research/sources/limine-v12.11.3/`
- **Origin:** `https://github.com/limine-bootloader/limine/blob/v12.11.3/CONFIG.md`

**Extract, for `build/limine.conf.in` and `build/lib/image.sh`:**
- On UEFI, Limine looks for `limine.conf` in the directory it was loaded from first, so `/EFI/BOOT/limine.conf` sits beside `BOOTX64.EFI` and `BOOTAA64.EFI`.
- The built-in macro `${ARCH}` expands to `x86-64`, `aarch64` or `riscv64` (also `ia-32` and `loongarch64`). One entry with `path: boot():/boot/${ARCH}/kernel.elf` serves every architecture.
- `timeout: 0` boots the default entry at once. `protocol: limine`, `path:` and `cmdline:` are per-entry options.
- `kaslr: yes`, per entry: a random address for a relocatable executable, and by default a random base for the direct map. Off unless asked for.

**From its source, linked and not archived** (`https://github.com/limine-bootloader/limine/tree/v12.11.3`, `common/lib/elf.c`, `common/lib/rand.s2.c`, `common/protos/limine.c`; retrieved 2026-12-31):
- The slide is a random 32-bit number, a multiple of the largest `p_align`, drawn again until the image ends below the top of the address space.
- Relocations are written before the pages are mapped, so read-only sections may have them. An `ET_DYN` image needs a `PT_DYNAMIC`.
- The randomness is RDSEED or RDRAND, `RNDR`, or the firmware's `EFI_RNG_PROTOCOL`; with none of them a PCG32 seeded from the time stamp counter.
- The direct map's base goes up by a multiple of 1 GiB, over a quarter of the higher half.

## dotnet/runtime 11.0.1: exception handling

- **What:** how NativeAOT throws and catches, MIT licence. For #120.
- **Version:** tag `v11.0.1`, the pinned ILCompiler. Retrieved 2026-12-31.
- **Linked, not archived:** read at the pinned origin, not copied.
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr`: `nativeaot/Runtime.Base/src/System/Runtime/ExceptionHandling.cs`, `nativeaot/Runtime/unix/UnixNativeCodeManager.cpp`, `nativeaot/Runtime/unix/UnwindHelpers.cpp`, `nativeaot/Runtime/{amd64,arm64,riscv64}/ExceptionHandling.S`, `tools/Common/Compiler/ObjectWriter/UnixObjectWriter.cs`.

**Extract, for the user runtime's `Exceptions/`:**
- **Description of a method** (the "language-specific data" that `.eh_frame` points to, in `.dotnet_eh_table`): a byte of flags: bits 0–1 the kind (0 method, 1 catch or finally, 2 filter), 4 has clauses, 8 is called from unmanaged code, 0x10 has associated data. A funclet has then two `int32`: where its method's description is, relative to the byte after the flags, and how far it is from the method's start. A method has the associated data (`int32`) and the clauses (`int32`, relative to itself), if the flags say so.
- **Clauses:** NativeFormat numbers: the count; for each the start of the `try`, its length × 4 + the kind (0 typed, 1 fault or finally, 2 filter), the handler; typed: an `int32` to the MethodTable, relative to itself; filter: the filter. Inner clauses come first.
- **Dispatch:** the first pass searches for a handler and runs filters, the second runs `finally` blocks up to it. An exception that leaves a handler goes on with the clauses after that handler's, without those of the same `try`. One that leaves a filter makes it false.
- **Calling a handler:** the exception in the first argument register, every callee-saved register as in the method's frame. A `catch` returns the address where the method goes on.

**Call frame data** is DWARF 5's (`https://dwarfstd.org/dwarf5std.html`, section 6.4) with the Linux Standard Base's `.eh_frame_hdr`. Neither was archived; `tests/Integration/CallFrameTests.cs` compares what the runtime reads with what LLVM reads.

## dotnet/runtime 11.0.1: the runtime helpers

- **What:** NativeAOT runtime and ILC source files from `dotnet/runtime`, MIT licence.
- **Version:** tag `v11.0.1`, commit `ee358105ac01d75539f3b08a5afd8230664af4ff`, the pinned ILCompiler. Retrieved 2026-12-16.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.1/src/coreclr`:
  - `nativeaot/Runtime.Base/src/System/Runtime/`: `TypeCast.cs`, `DispatchResolve.cs`, `CachedInterfaceDispatch.cs`, `RuntimeExports.cs`;
  - `nativeaot/Common/src/Internal/Runtime/`: `MethodTable.cs`, `CompilerHelpers/StartupCodeHelpers.cs`, `TypeLoader/ExternalReferencesTable.cs`;
  - `nativeaot/System.Private.CoreLib/src/`: `Internal/Runtime/Dispatch.cs`, `System/Runtime/CompilerServices/ClassConstructorRunner.cs`;
  - `nativeaot/Runtime/`: `TypeManager.cpp`, `TypeManager.h`, `<arch>/DispatchResolve.S`;
  - `runtime/<arch>/WriteBarriers.S`;
  - `tools/Common/Internal/Runtime/`: `MethodTable.Constants.cs`, `ModuleHeaders.cs`, `MetadataBlob.cs`, `RuntimeConstants.cs`, `EETypeBuilderHelpers.cs`;
  - `tools/Common/Internal/NativeFormat/`: `NativeFormatReader.cs`, `NativeFormatReader.Primitives.cs`, `NativeFormatWriter.cs`;
  - `tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/`: `DispatchCellNode.cs`, `InterfaceDispatchCellInfoSectionNode.cs`.

**Extract, for the kernel's runtime helpers (`Core/Rt`, `Hal/<Arch>/RuntimeStubs.S`; wiki page `Runtime-helpers`):**
- **MethodTable:** a 24-byte header `{ uint flags, uint base size, related type, ushort vtable slots, ushort interfaces, uint hash }`, the vtable, the interface map (absolute pointers), then optional fields as 32-bit relative pointers in a fixed order: type manager, writable data, dispatch map (if `HasDispatchMap`, 0x40000), finalizer, sealed vtable (if 0x400000), generic definition and composition (if `IsGeneric`, 0x2000000). The element type is bits 26–30, the kind bits 16–17 (parameterized = 0x20000), generic variance 0x800000. The extra flags in the low 16 bits (when there is no component size) hold the value-type padding (bits 5–7) and log2 of the `Nullable` value offset (bits 8–10).
- **Dispatch map:** four `ushort` counts (standard, default, standard static, default static), then 6-byte entries `{ interface index, interface slot, implementation slot }`. `FindInterfaceMethodImplementationTarget` searches the type and its bases, standard entries first, then default ones; a slot below the vtable size is read from the object's own vtable, a higher one from the matching type's sealed vtable; `0xFFFE` is a diamond and `0xFFFF` a reabstraction.
- **Interface dispatch in .NET 11:** a 16-byte cell `{ cached MethodTable, cached target }` per call site (section 210), with `this` in the first argument register and the cell in `r11`/`x11`/`t5`. On a miss, `Dispatch.ResolveDispatch` takes the cell's index into the NativeFormat array of section 209 (an entry only every 100 cells, the lookup walking back) for an index into the native references blob (section 300 + 31, relative pointers) and the slot. `RhpDispatchResolve` takes the cell in the second argument register and returns the target; it serves generic virtual method cells (section 215).
- **Module header:** `ReadyToRunHeader` `{ 'RTR', major 26, minor, flags, ushort section count, byte entry size 16, byte entry type }`, then rows `{ int32 id, int32 length, pointer start }`.
- **Casting** (`AreTypesAssignableInternalUncached`), **boxing** (`RhBox`, `RhUnbox2`, `RhUnboxNullable`, `UnboxAnyTypeCompare`) and **GC static bases** (`InitializeStatics`: cells whose relative pointer has bit 0 set get an object, with bit 1 also the preinitialised contents copied in) as wiki page `Toolchain` describes.
- **Write barriers:** registers and names per architecture, as in `.learnings/write-barrier-names-and-registers-differ-per-architecture.md`.
- **`EETypeBuilderHelpers.ComputeFlagsEx`** reads `Nullable<T>`'s field `value` by name.

## SipHash reference vectors

- **What:** `vectors.h` from the SipHash reference implementation by Aumasson and Bernstein, offered under CC0 1.0, MIT or Apache-2.0 with LLVM exception; used under CC0.
- **Version:** commit `32d067603b93b47828700880649198e0bfbbcffa`. Retrieved 2026-12-16.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/veorq/SipHash/blob/32d067603b93b47828700880649198e0bfbbcffa/vectors.h`

**Extract:** `vectors_sip64` holds the 64 SipHash-2-4 outputs for key `00 01 … 0f` and messages `00 01 … (n − 1)`, n = 0 to 63, as bytes; `tests/Host/SipHash24Tests.cs` holds them as little-endian 64-bit values. The first, for the empty message, is `0x726FDB47DD0E0E31`.

## ACPI table layouts (ACPICA 20260930 headers)

- **What:** the ACPI table definitions from ACPICA, the reference ACPI implementation: `actbl.h` (RSDP, RSDT/XSDT, table header, GAS, FADT), `actbl1.h` (GTDT, HPET, the common subtable header), `actbl2.h` (MADT and every subtable; PPTT), `actbl3.h` (SPCR; SLIT and SRAT) and `acconfig.h` (RSDP checksum lengths). Dual licence `BSD-3-Clause OR GPL-2.0-only`.
- **Version:** ACPICA release tag `20260930` (commit `e85aa3bebaae81ed1e6d163511ac7e1eafe732cf`). Its headers already carry ACPI 6.6 and 6.7 additions (RISC-V MADT types, GICv5). Retrieved 2026-12-17.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/acpica/acpica/tree/20260930/source/include`
- **AML test suite:** `https://github.com/acpica/acpica/tree/20260930/tests/aslts`, run by `build/aml-conformance.sh` (#62). Neither its sources nor its tables are kept here. ACPICA itself fails some of its checks, so the reference is what `acpiexec` gives.
- **AML behaviour:** the interpreter's sources, `https://github.com/acpica/acpica/tree/20260930/source/components` (`dispatcher/`, `executer/`, `namespace/`, `tables/`, `utilities/`), read for #62 on 2026-12-22. The extract at the end of this entry gives behaviour only; no code was taken.
- **Not archived: the ACPI specification itself.** `https://uefi.org/specs/ACPI/6.6/` and the 6.6 PDF answer HTTP 403 to non-browser clients, and no other official mirror was found. ACPICA's packed (`#pragma pack(1)`) structures are used instead as the primary source for layouts. Facts the headers do not state are marked "unverified" below.

**Extract, for M4 ACPI parsing (x64 MADT/FADT/HPET, arm64 MADT/GTDT/SPCR):** all offsets are bytes from the start of the structure, all fields little-endian and unaligned (the structures are packed).
- **RSDP** (36 bytes, no common header): `"RSD PTR "` 8@0; Checksum u8@8; OemId 6@9; Revision u8@15 (0 = ACPI 1.0, 2 = ACPI 2.0+); RsdtAddress u32@16; Length u32@20; XsdtAddress u64@24; ExtendedChecksum u8@32; reserved 3@33. The first 20 bytes sum to 0 mod 256 (`ACPI_RSDP_CHECKSUM_LENGTH`); with revision ≥ 2 all 36 bytes do too (`ACPI_RSDP_XCHECKSUM_LENGTH`). Legacy BIOS search (not needed under Limine): 16-byte steps through the EBDA (segment at physical `0x40E`, first 1 KiB) and `0xE0000`–`0xFFFFF`.
- **Common table header** (36 bytes): Signature 4@0, Length u32@4 (whole table), Revision u8@8, Checksum u8@9, OemId 6@10, OemTableId 8@16, OemRevision u32@24, CreatorId 4@28, CreatorRevision u32@32. All `Length` bytes of a table sum to 0 mod 256.
- **XSDT:** header, then `(Length − 36) / 8` u64 physical addresses from offset 36 (not 8-byte aligned). RSDT is the same with u32 entries.
- **Generic Address Structure** (12 bytes): SpaceId u8@0 (0 system memory, 1 system I/O), BitWidth u8@1, BitOffset u8@2, AccessWidth u8@3, Address u64@4. The AccessWidth encoding (1 byte, 2 word, 3 dword, 4 qword) is not in the headers: unverified, but QEMU writes 3 for a 32-bit UART register.
- **FADT** (`"FACP"`, 276 bytes at revision 6): SCI_INT u16@46, PM_TMR_BLK u32@76 (I/O port), PM_TMR_LEN u8@91 (4 when the timer exists), IAPC_BOOT_ARCH u16@109 (bit 0 LEGACY_DEVICES, bit 1 8042, bit 5 no CMOS RTC), Flags u32@112, ARM_BOOT_ARCH u16@129, minor revision u8@131, X_PM_TMR_BLK GAS@208. Flags bit 8 TMR_VAL_EXT (1 = 32-bit PM timer, 0 = 24-bit), bit 20 HW_REDUCED_ACPI (no fixed hardware, so no PM timer). The rule "use X_PM_TMR_BLK when its address is non-zero, else PM_TMR_BLK" is the usual ACPI reading but unverified here.
- **ACPI PM timer:** 3.579545 MHz (ICH9 datasheet `PM1_TMR`: 14.31818 MHz ÷ 4; QEMU `PM_TIMER_FREQUENCY 3579545`). 24-bit counter unless TMR_VAL_EXT; wraps every 2^24 / 3.579545 MHz ≈ 4.69 s (ICH9 says bit 22 falls every 2.3435 s).
- **MADT** (`"APIC"`): header; LocalInterruptControllerAddress u32@36 (xAPIC MMIO base); Flags u32@40 (bit 0 PCAT_COMPAT = dual 8259s present, must be masked); subtables from 44, each `{Type u8@0, Length u8@1}`. Walk by `Length`, never by struct size: structures grow between revisions.
  - Type 0 Processor Local APIC (8): ProcessorUid u8@2, ApicId u8@3, Flags u32@4. MADT flags for types 0 and 9: bit 0 Enabled, bit 1 Online Capable.
  - Type 1 I/O APIC (12): IoApicId u8@2, reserved u8@3, Address u32@4, GlobalSystemInterruptBase u32@8.
  - Type 2 Interrupt Source Override (10): Bus u8@2 (0 = ISA), Source u8@3 (ISA IRQ), GSI u32@4, MPS INTI flags u16@8.
  - MPS INTI flags (types 2, 3, 4, 0xA): bits 1:0 polarity 0 conforms to bus, 1 active high, 2 reserved, 3 active low; bits 3:2 trigger 0 conforms to bus, 1 edge, 2 reserved, 3 level. "Conforms" means ISA defaults (edge, active high); that default is standard practice, unverified here.
  - Type 3 NMI Source (8): Flags u16@2, GSI u32@4.
  - Type 4 Local APIC NMI (6): ProcessorUid u8@2, Flags u16@3, LINT# u8@5. Uid 0xFF meaning "all processors" is unverified (not in the headers).
  - Type 5 Local APIC Address Override (12): reserved u16@2, Address u64@4; replaces the 32-bit address at offset 36.
  - Type 9 Processor Local x2APIC (16): reserved u16@2, X2ApicId u32@4, Flags u32@8, ProcessorUid u32@12.
  - Type 0xA Local x2APIC NMI (12): Flags u16@2, ProcessorUid u32@4, LINT# u8@8, reserved 3@9.
  - Type 0xB GICC: reserved u16@2, CpuInterfaceNumber u32@4, Uid u32@8, Flags u32@12 (bit 0 Enabled, 1 performance IRQ mode, 2 VGIC maintenance IRQ mode, 3 online capable, 4 GICR non-coherent), ParkingProtocolVersion u32@16, PerformanceInterruptGsiv u32@20, ParkedAddress u64@24, PhysicalBaseAddress u64@32 (GICv2 GICC MMIO), GICV u64@40, GICH u64@48, VgicMaintenanceInterrupt u32@56, GICRBaseAddress u64@60 (this CPU's redistributor; 0 when the GICR structure is used), MPIDR u64@68, ProcessorPowerEfficiencyClass u8@76, reserved u8@77, SPE overflow GSIV u16@78; length 80 through ACPI 6.4. ACPI 6.5 adds TRBE GSIV u16@80 (length 82); ACPICA's ACPI 6.7 layout adds IAFFID u16@82 and IRS ID u32@84 for GICv5.
  - Type 0xC GICD (24): reserved u16@2, GicId u32@4, PhysicalBaseAddress u64@8, SystemVectorBase u32@16, GicVersion u8@20 (0 none: discover from hardware, 1 GICv1, 2 GICv2, 3 GICv3, 4 GICv4, 5 GICv5), reserved 3@21.
  - Type 0xD GIC MSI Frame (24): reserved u16@2, FrameId u32@4, PhysicalBaseAddress u64@8, Flags u32@16 (bit 0 SPI count/base override), SpiCount u16@20, SpiBase u16@22.
  - Type 0xE GICR (16): Flags u8@2 (bit 0 non-coherent), reserved u8@3, DiscoveryRangeBaseAddress u64@4, DiscoveryRangeLength u32@12. Walk the range by redistributor frames until `GICR_TYPER.Last` (see the GIC entry).
  - Type 0xF GIC ITS (20): Flags u8@2, reserved u8@3, GicItsId u32@4, PhysicalBaseAddress u64@8, reserved u32@16.
  - RISC-V (ACPICA types; in the ACPI 6.6 spec, which was not readable): 0x18 RINTC (36): Version u8@2, reserved u8@3, Flags u32@4, HartId u64@8, Uid u32@16, ExtIntcId u32@20, ImsicBaseAddress u64@24, ImsicSize u32@32. 0x19 IMSIC (16): Version@2, reserved@3, Flags u32@4, NumIds u16@8, NumGuestIds u16@10, GuestIndexBits u8@12, HartIndexBits u8@13, GroupIndexBits u8@14, GroupIndexShift u8@15. 0x1A APLIC (36): Version@2, AplicId u8@3, Flags u32@4, HardwareId 8@8, NumIdcs u16@16, NumSources u16@18, GsiBase u32@20, BaseAddress u64@24, Size u32@32. 0x1B PLIC (36): Version@2, PlicId u8@3, HardwareId 8@4, TotalExternalInterrupts u16@12, MaxPriority u16@14, Flags u32@16, Size u32@20, BaseAddress u64@24, GsiBase u32@32.
  - Other types (ACPICA): 6 I/O SAPIC, 7 Local SAPIC, 8 Platform Interrupt Source, 0x10 Multiprocessor Wakeup, 0x11–0x17 LoongArch, 0x1C–0x1E GICv5, 0x80–0xFF OEM. Skip unknown types.
- **GTDT** (`"GTDT"`): CntControlBase u64@36 (`0xFFFFFFFFFFFFFFFF` = none), reserved u32@44, Secure EL1 timer GSIV u32@48 / flags u32@52, Non-secure EL1 (physical) GSIV@56 / flags@60, Virtual EL1 GSIV@64 / flags@68, Non-secure EL2 (physical) GSIV@72 / flags@76, CntReadBase u64@80, PlatformTimerCount u32@88, PlatformTimerOffset u32@92; revision 3 adds Virtual EL2 GSIV u32@96 / flags u32@100 (0 = absent). Timer flags: bit 0 mode (1 edge, 0 level), bit 1 polarity (1 active low, 0 active high), bit 2 always-on. The bit meanings are confirmed by QEMU's GTDT builder comment ("0 … Level triggered", "0: Interrupt is Active high"); the GSIV is the GIC INTID itself (27 for the EL1 virtual timer on QEMU virt).
- **HPET table** (`"HPET"`, 56 bytes): EventTimerBlockId u32@36 (copy of the capabilities register's low 32 bits), BaseAddress GAS@40 (space 0, memory), HpetNumber u8@52, MinimumClockTick u16@53, PageProtection u8@55.
- **SPCR**: see the SPCR entry; ACPICA's `acpi_table_spcr` matches it (InterfaceType u8@36, SerialPort GAS@40, InterruptType u8@52, PcInterrupt u8@53, Interrupt u32@54).

**Extract, for M5 CPU and NUMA topology from ACPI (task #25):** offsets are bytes from the start of the structure; tables are packed and little-endian. Which tables QEMU actually builds is in the QEMU entry.
- **PPTT** (`"PPTT"`, `actbl2.h`, ACPI 6.2+): the 36-byte header, then subtables `{Type u8@0, Length u8@1}` from offset 36.
  - Type 0 Processor Hierarchy Node (20 + 4·n bytes): reserved u16@2, Flags u32@4, Parent u32@8, AcpiProcessorId u32@12, NumberOfPrivResources u32@16, then n u32 private resources (references to cache or ID structures) from 20. Flags: bit 0 physical package, bit 1 ACPI processor ID valid, bit 2 processor is a thread (ACPI 6.3), bit 3 node is a leaf (6.3), bit 4 identical implementation (6.3). Parent and the private-resource references are byte offsets from the start of the PPTT (0 = no parent); the headers do not say this, but QEMU computes them as `table_data->len - pptt_start`, which includes the 36-byte header. A leaf with bit 1 set carries the ACPI Processor UID that matches the MADT LAPIC/x2APIC/GICC/RINTC `Uid`.
  - Type 1 Cache (24 bytes; 28 in PPTT revision 3): reserved u16@2, Flags u32@4, NextLevelOfCache u32@8 (offset), Size u32@12, NumberOfSets u32@16, Associativity u8@20, Attributes u8@21, LineSize u16@22; revision 3 adds CacheId u32@24. Flags bits 0–7 say which fields are valid: size, sets, associativity, allocation type, cache type, write policy, line size, cache ID. Attributes bits 1:0 allocation (0 read, 1 write, 2 or 3 read and write), bits 3:2 type (0 data, 1 instruction, 2 or 3 unified), bit 4 write policy (0 write-back, 1 write-through).
  - Type 2 ID (30 bytes): reserved u16@2, VendorId u32@4, Level1Id u64@8, Level2Id u64@16, MajorRev u16@24, MinorRev u16@26, SpinRev u16@28.
- **SRAT** (`"SRAT"`, `actbl3.h`): header, TableRevision u32@36 ("must be value 1"), reserved u64@40, subtables from 48.
  - Type 0 Processor Local APIC/SAPIC Affinity (16): ProximityDomainLo u8@2, ApicId u8@3, Flags u32@4 (bit 0 enabled), LocalSapicEid u8@8, ProximityDomainHi 3@9 (domain bits 31:8), ClockDomain u32@12.
  - Type 1 Memory Affinity (40): ProximityDomain u32@2, reserved u16@6, BaseAddress u64@8, Length u64@16, reserved u32@24, Flags u32@28 (bit 0 enabled, 1 hot-pluggable, 2 non-volatile, 3 specific-purpose), reserved u64@32.
  - Type 2 Processor Local x2APIC Affinity (24): reserved u16@2, ProximityDomain u32@4, X2ApicId u32@8, Flags u32@12 (bit 0 enabled), ClockDomain u32@16, reserved u32@20.
  - Type 3 GICC Affinity (18): ProximityDomain u32@2 (no reserved field before it), AcpiProcessorUid u32@6, Flags u32@10 (bit 0 enabled), ClockDomain u32@14.
  - Type 4 GIC ITS Affinity (12): ProximityDomain u32@2, reserved u16@6, ItsId u32@8. Types 5 Generic Initiator and 6 Generic Port (32): reserved u8@2, DeviceHandleType u8@3, ProximityDomain u32@4, DeviceHandle 16@8, Flags u32@24 (bit 0 enabled, bit 1 architectural transactions), reserved u32@28.
  - Type 7 RINTC Affinity (20, ACPI 6.6): reserved u16@2, ProximityDomain u32@4, AcpiProcessorUid u32@8, Flags u32@12 (bit 0 enabled), ClockDomain u32@16.
  - Entries with the enabled bit clear must be ignored (QEMU pads x86 SRATs with all-zero, disabled memory entries).
- **SLIT** (`"SLIT"`, `actbl3.h`): header, LocalityCount u64@36, then LocalityCount² u8 entries from 44, row-major: entry[i·N + j] = relative distance from locality (proximity domain) i to j. 10 = local (QEMU, `hw/core/numa.c`: "the distance of a node to itself is always 10"; minimum 10). The meaning of 255 ("unreachable") is from the ACPI specification, which was not readable: unverified.

**Extract, for M10 AML interpretation (task #62):** what ACPICA 20260930 does where the specification is open or firmware depends on it.
- **To integer.** A string converts implicitly as hexadecimal, with or without `0x`; `ToInteger` reads decimal unless there is a `0x`. Both skip leading white space and stop at the first other character or when the integer is full. A buffer gives its first 4 or 8 bytes, little-endian; an empty one is an error.
- **To string.** An integer converts implicitly to all its hexadecimal digits; `ToHexString` puts `0x` first, `ToDecimalString` leaves out leading zeros. A buffer becomes `0xNN` separated by spaces implicitly, by commas in `ToHexString`, and decimal with commas in `ToDecimalString`.
- **To buffer.** An integer gives 4 or 8 bytes; a string its bytes and the terminator.
- **Store.** A named integer, string or buffer converts the source to its own type; a buffer keeps its length (longer data is cut, shorter is followed by zeros) unless it was empty. A package takes only a package. Devices, events, mutexes, regions, processors, power resources and thermal zones cannot be stored to. `CopyObject` replaces the object, except a field. A store to an argument that holds a `RefOf` reference goes to what it refers to, without conversion; a store to a local, or to `RefOf (Arg0)`, replaces what is held. The converting operators (`ToInteger`, `ToBuffer`, `ToString`, `ToHexString`, `ToDecimalString`), `FromBCD` and `ToBCD` do not convert to a named target's type but give it theirs.
- **References.** `DerefOf` goes one step. A name in a string may be in lower case. In a package, the name of a device is a reference; of a region, method or other object, the object; of a field, its value.
- **Resource templates.** An end tag needs its checksum byte; the reserved descriptor types are errors.
- **Index and bank registers.** A value too large for the register is an error.
- **Regions** declared by a table are placed once all tables are loaded, before the first `_INI`.
- **Concatenate.** The first operand's type decides; two integers make a buffer; an object without a value becomes text such as `[Device Object]`.
- **Comparison.** The second operand converts to the first one's type; strings and buffers compare by bytes, then by length. `Match` puts the match value first, and a failed conversion is no match.
- **Fields.** One wider than an integer, or made by `CreateField`, reads as a buffer. `AnyAcc` and buffer fields access bytes. A write that covers part of a unit reads it first, or fills it with ones or zeros, by the update rule.
- **Mutexes.** Acquire needs a sync level at least the current one; release needs the mutex's level to equal the current one, and goes back to the level before the mutex taken last. All levels are per thread. A serialized method sets the level to its own and puts the old one back at its end, whatever it still holds.
- **`Load`** puts the table under the root, though the specification says otherwise, and gives Ones. `LoadTable` gives 0 when there is no such table.
- **Limits.** 30 s in one loop, 2 s in one `Sleep`, 255 nested calls, 255 µs in one `Stall`.
- **`_OSI`** knows "Windows 2000" to "Windows 2022" with their service packs, and "Extended Address Space Descriptor".

**Extract, for the Embedded Controller (task #64):** from `source/include/actbl1.h` and `components/events/evregion.c` at the same tag, and, for behaviour only, Linux v6.12 `drivers/acpi/ec.c` (`https://github.com/torvalds/linux/blob/v6.12/drivers/acpi/ec.c`), read on 2026-12-22. Linux is under the GPL; no code was taken.
- **Registers.** Status: bit 0 a byte waits for the host, bit 1 the controller has not taken the last byte, bit 3 that byte is a command, bit 4 burst, bit 5 events pending. Commands: 0x80 read, 0x81 write, 0x82 and 0x83 burst on and off, 0x84 query. A query gives the event's number, 0 for none.
- **`_CRS`** gives the data port first and the command/status port second. **ECDT:** after the header a generic address for command/status (offset 36), one for data (48), the UID u32@60, the GPE u8@64, and the device's path as text (65).
- **Linux** waits 500 ms for one command, handles at most 16 queries at once, and starts the controller before the devices' `_INI`. Some machines' ECDT has wrong addresses.
- **`_REG`.** ACPICA also runs it for a controller that declares no region of its own.

**Extract, for the namespace's devices (task #65):** from `source/include/amlresrc.h` at the same tag, and, for behaviour only, Linux v6.12 `drivers/acpi/pci_root.c`, `pci_link.c`, `pci_irq.c`, `resource.c` and `include/linux/acpi.h` (`https://github.com/torvalds/linux/tree/v6.12/drivers/acpi`), read on 2026-12-23. No code was taken.
- **Small descriptors:** type in bits 3 to 6, length in bits 0 to 2. IRQ 0x20: mask u16@1, optional flags@3 (bit 0 edge, bit 3 active low, bit 4 shared; edge and high without them). I/O 0x40: minimum u16@2, length u8@7. Fixed I/O 0x48: u16@1, length u8@3. End 0x78.
- **Large descriptors:** tag, length u16@1. Memory32 0x85: minimum u32@4, length u32@16. Fixed 0x86: u32@4, u32@8. Address spaces 0x87 (32 bits), 0x88 (16), 0x8A (64): type@3 (0 memory, 1 I/O, 2 buses), flags@4 (bit 0 consumer), then from 6 granularity, minimum, maximum, translation, length; 0x8B the same from 8. Interrupts 0x89: flags@3 (bit 1 edge, bit 2 low, bit 3 shared), count@4, u32 each. GPIO 0x8C: pin table offset u16@14, controller name offset u16@17.
- **`_OSC`** for a PCI host bridge: three words. Word 1: bit 0 query on input; on output 0x02 failed, 0x04 unknown UUID, 0x08 unknown revision, 0x10 some bits were taken away. Word 2, support: 0x01 extended configuration, 0x02 ASPM, 0x04 clock power management, 0x08 segments, 0x10 MSI. Word 3, control: 0x01 native hot-plug, 0x02 SHPC, 0x04 PME, 0x08 AER, 0x10 the capability structure. Linux queries until nothing is taken away, and asks for nothing without the capability structure.
- **`_PRT`:** address, pin (0 INTA), source, index. Without a source the index is the line: level, active low with I/O APICs, active high with a GIC. An unset link gets the last of its `_PRS`; Linux trusts `_SRS` over a `_CRS` that does not follow it.

**Extract, for the platform's events (task #66):** offsets and bits from `source/include/actbl.h` and `aclocal.h` at the same tag, checked on 2026-12-24.
- **FADT:** FACS u32@36 (X_ u64@132), SCI_INT u16@46, SMI_CMD u32@48, ACPI_ENABLE u8@52. Ports u32: PM1a and PM1b event @56 and @60, control @64 and @68, GPE0 and GPE1 @80 and @84. Lengths u8: PM1 event @88, control @89, GPE0 @92, GPE1 @93; GPE1's first number u8@94. Extended addresses (12 bytes each): PM1 event @148 and @160, control @172 and @184, GPE @220 and @232. Flags u32@112: bit 4 and bit 5 set when the power and sleep buttons are devices, bit 20 hardware-reduced.
- **PM1 event block:** status in the first half, enable in the second. Bit 5 global lock, 8 power button, 9 sleep button; writing 1 clears a status. **PM1 control:** bit 0 SCI_EN, bit 2 tells the firmware that the global lock is free. **GPE blocks:** also status, then enable, one bit an event.
- **FACS:** signature "FACS", length u32@4, global lock u32@16: bit 0 someone waits, bit 1 owned.
- **QEMU q35** (seen in its tables, 10.2.1): interrupt 9, GPE0 at port 0x620, no GPE1, a fixed power button. A card plugged in or asked to go behind a root port raises GPE 1, whose method notifies the slot's device with 1 or 3.

**Extract, for batteries and thermal zones (task #67):** the results' types from `source/include/acpredef.h` at the same tag, and, for the order of the fields only, Linux v6.12 `drivers/acpi/battery.c` and `include/acpi/battery.h` (`https://github.com/torvalds/linux/blob/v6.12/drivers/acpi/battery.c`), read on 2026-12-24. Linux is under the GPL, so nothing of it is copied.
- **`_BST`:** four integers: state, rate, remaining capacity, voltage.
- **`_BIF`:** nine integers (power unit, design capacity, last full capacity, technology, design voltage, warning, low, two granularities), then four strings (model, serial number, type, maker).
- **`_BIX`:** sixteen integers (revision, then the first seven of `_BIF`, cycles, accuracy, the longest and shortest sampling times, the longest and shortest averaging intervals, two granularities), then the same strings. Revision 1 adds a 21st element.
- **Notifications of a battery:** 0x80 its state, 0x81 its description, 0x82 its threshold.
- **`_ALx`** is a package of references, of any length; `_ACx`, `_LID`, `_PSR` and `_TZP` are integers.

**Extract, for sleep states (task #68):** what ACPICA 20260930 does, from `source/components/hardware/hwxface.c`, `hwxfsleep.c` and `hwsleep.c` at the same tag, read on 2026-12-24.
- **`\_Sx`:** a package. With one integer, its low byte is for PM1a and the next byte for PM1b; with more, the first two integers.
- **Before a sleep:** `_PTS` with the state, whose failure stops the sleep; then `\_SI._SST` with 3 for S1 to S3, 4 for S4 and 0 for S5, whose failure does not count.
- **After it:** `_SST(2)`, the platform's events on again, `_WAK` with the state, `_SST(1)`.
- **QEMU 10.2.1:** q35 has S3 1/1, S4 2/2, S5 0/0 and no `_PTS` or `_WAK`; its PM1a control register is port 0x604. arm64 `virt` has no `\_Sx`.

**Extract, for event devices (task #69):** behaviour only, from Linux v6.12 `drivers/acpi/evged.c` (`https://github.com/torvalds/linux/blob/v6.12/drivers/acpi/evged.c`), read on 2026-12-24. It is under the GPL, and nothing of it is copied.
- For each interrupt of `ACPI0013`'s `_CRS` up to number 255, the method `_Exx` (edge) or `_Lxx` (level) if there is one, otherwise `_EVT` with the number as its argument. The line stays masked while the method runs.
- **QEMU 10.2.1 `virt`:** interrupt 0x29, edge, active high; `_EVT` reads a selector at 0x0908_0000 in which bit 1 is the power button.

**Extract, for M10 operation regions (task #63):** what ACPICA 20260930 does, from `events/evrgnini.c`, `events/evregion.c`, `hardware/hwpci.c`, `hardware/hwvalid.c` and `namespace/nsinit.c`.
- **PCI function of a region:** `_SEG` and `_BBN` of the nearest device above whose `_HID` or `_CID` is PNP0A03 or PNP0A08, both 0 by default. Then each device's `_ADR` from there down (high word device, low word function), devices without one passed over. Header type 1 or 2 (bits 6:0 of configuration byte 0x0E) means a bridge: the next device is on its secondary bus, byte 0x19.
- **`_REG`** runs with (space, 1) after `\_INI` and `\_SB._INI` and before the devices' `_INI`. Never for memory, I/O ports or data tables, which are always accessible.
- **Protected ports:** 0x00-0x0F, 0x20-0x21, 0x40-0x43, 0x48-0x4B, 0x70-0x71, 0x74-0x76, 0x81-0x83, 0x87, 0x89-0x8B, 0x8F-0x91, 0x93-0x94, 0x96-0x97, 0xA0-0xA1, 0xC0-0xDF, 0x4D0-0x4D1, 0xCF8-0xCFF. An access that touches one is done byte by byte without the protected ones, and succeeds; a skipped byte reads as 0.

## Serial Port Console Redirection (SPCR) and Debug Port (DBG2) tables

- **What:** Microsoft's SPCR specification and the DBG2 specification (whose Table 3 defines SPCR's interface types), from the `MicrosoftDocs/windows-driver-docs` repository. The repository licenses its documentation under CC-BY-4.0 (`LICENSE` kept beside the files), so the copies are committed. The patent notice in the SPCR text is kept as published.
- **Version:** SPCR revision 1.10 (table revision 4), DBG2 as of 2023-04-10, at repository commit `9200c269a81be4c37b92a989e67b0dc64833b7eb` (2026-12-11). Retrieved 2026-12-17.
- **Archived:** `research/sources/ms-windows-driver-docs-9200c26/`
- **Origin:** `https://github.com/MicrosoftDocs/windows-driver-docs/blob/9200c269a81be4c37b92a989e67b0dc64833b7eb/windows-driver-docs-pr/bringup/serial-port-console-redirection-table.md` and `…/bringup/acpi-debug-port-table.md` (published at `https://learn.microsoft.com/windows-hardware/drivers/bringup/serial-port-console-redirection-table`).

**Extract, for finding the console UART and its interrupt from ACPI (x64 COM1, arm64 PL011):**
- Layout: header (36); InterfaceType u8@36; reserved 3@37; BaseAddress GAS@40 (0 = redirection disabled); InterruptType u8@52; IRQ u8@53; GlobalSystemInterrupt u32@54; ConfiguredBaudRate u8@58 (0 as is, 3 9600, 4 19200, 6 57600, 7 115200); Parity@59; StopBits@60; FlowControl@61; TerminalType@62; Language@63; PCI DeviceId u16@64, VendorId u16@66 (0xFFFF if not PCI), Bus@68, Device@69, Function@70, PciFlags u32@71, Segment@75; UartClockFrequency u32@76 (revision ≥ 3, 0 = unknown); PreciseBaudRate u32@80, NamespaceStringLength u16@84, NamespaceStringOffset u16@86 (revision ≥ 4).
- InterfaceType: revision 1 has 0 = full 16550, 1 = 16450. Revision ≥ 2 uses the DBG2 serial subtypes: `0x0000` full 16550 (port I/O, x86), `0x0001` 16550 subset (DBGP rev 1), `0x0003` Arm PL011, `0x000D` (deprecated) Arm SBSA 32-bit-only generic UART, `0x000E` Arm SBSA generic UART, `0x0012` 16550-compatible with parameters from the GAS (recommended for MMIO 16550s), `0x0015` RISC-V SBI console.
- InterruptType bits: 0 dual-8259 IRQ (then IRQ u8@53 is valid: 2–7, 9–12, 14–15), 1 I/O APIC GSI, 2 I/O SAPIC GSI, 3 Arm GIC GSI, 4 RISC-V PLIC/APLIC GSI; 0 means polled only. A PC with both an 8259 and an I/O APIC sets bit 0 and bit 1. For a GIC, the GSI must be an SPI: never 0–31 or 1056–1119.
- COM1 example from the text: GAS `{1, 8, 0, 0, 0x3F8}` (system I/O, 8-bit). QEMU's arm virt SPCR (revision 2): type 3 (PL011), GAS memory 32-bit access size 3 at `0x09000000`, InterruptType bit 3, GSI 33.

## IA-PC HPET specification 1.0a

- **What:** Intel's IA-PC HPET (High Precision Event Timers) Specification, revision 1.0a, October 2004.
- **Version:** 1.0a. Retrieved 2026-12-17.
- **Archived:** `research/local/intel-hpet-1.0a/hpet-1.0a.pdf` (not committed: the licence does not permit redistribution)
- **Origin:** `https://www.intel.com/content/dam/www/public/us/en/documents/technical-specifications/software-developers-hpet-spec-1-0a.pdf`

**Extract, for calibrating the LAPIC timer and the clock fallback on x64:**
- Register block: 1 KiB of MMIO at the ACPI HPET table's BaseAddress. 32-bit accesses only to offsets ≡ 0 mod 4 within a register, 64-bit only to its start; never across a register; read-modify-write reserved bits.
- `0x000` General Capabilities and ID (RO, 64-bit): bits 63:32 COUNTER_CLK_PERIOD in femtoseconds (non-zero, ≤ `0x05F5E100` = 100 ns); 31:16 VENDOR_ID; 15 LEG_RT_CAP; 13 COUNT_SIZE_CAP (1 = 64-bit main counter, 0 = 32-bit); 12:8 NUM_TIM_CAP (number of the last timer, so timers = value + 1); 7:0 REV_ID (non-zero). Frequency = 10^15 / period Hz.
- `0x010` General Configuration: bit 0 ENABLE_CNF (0 halts the main counter and all timer interrupts; 1 runs it), bit 1 LEG_RT_CNF (legacy replacement: timer 0 → IRQ0 on 8259 / IRQ2 on the I/O APIC, timer 1 → IRQ8). Bits 15:8 belong to the manufacturer: preserve them.
- `0x020` General Interrupt Status: bit n Tn_INT_STS, write 1 to clear, meaningful only for level-triggered timers.
- `0x0F0` Main Counter Value (64-bit): write only while halted; a 32-bit counter reads 0 in the upper half; reads are monotonic. 32-bit software reading a 64-bit counter must handle rollover between the halves.
- Timer N at `0x100 + 0x20·N`: Configuration and Capability (bit 1 INT_TYPE 0 edge / 1 level, bit 2 INT_ENB, bit 3 TYPE periodic, bit 4 PER_INT_CAP, bit 5 SIZE_CAP, bit 6 VAL_SET, bit 8 32MODE, bits 13:9 INT_ROUTE, bit 14 FSB_EN, bit 15 FSB_INT_DEL_CAP, bits 63:32 INT_ROUTE_CAP); comparator at `0x108 + 0x20·N`; FSB route at `0x110 + 0x20·N`.
- Start/read for calibration: read the period; clear ENABLE_CNF; optionally write 0 to `0x0F0`; set ENABLE_CNF; read `0x0F0`. HPET interrupts are active high.
- Erratum in the spec: its driver steps say "Set the Overall Enable bit (Offset 04h, bit 0)"; the register map puts ENABLE_CNF at offset `0x10`, bit 0, which QEMU also uses (`HPET_CFG 0x010`).
- ACPI HPET table layout: in the ACPICA entry.

## Intel 64 and IA-32 SDM, revision 093 (September 2026)

- **What:** Intel 64 and IA-32 Architectures Software Developer's Manual, combined Volume 1 (253665-093US), combined Volume 2 (325383-093US) and combined Volume 3 (325384-093US).
- **Version:** 093, September 2026. Retrieved 2026-12-17.
- **Archived:** `research/local/intel-sdm-093/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://cdrdv2.intel.com/v1/dl/getContent/671436` (Vol. 1), `…/671110` (Vol. 2), `…/671447` (Vol. 3), from `https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html`.

**Extract, for the x64 LAPIC/x2APIC, the TSC clock and FP/SIMD save (Vol. 3A ch. 13, Vol. 3B §20.17, Vol. 1 ch. 13 and ch. 21, Vol. 2A FXSAVE):**
- **IA32_APIC_BASE** (MSR `0x1B`): bit 8 BSP, bit 10 EXTD (x2APIC mode), bit 11 EN (global enable), bits MAXPHYADDR−1:12 base (reset `0xFEE00000`). EN/EXTD: 00 disabled, 01 invalid, 10 xAPIC, 11 x2APIC. Leaving x2APIC requires writing EN = EXTD = 0; writing EN = 1, EXTD = 0 from x2APIC mode raises #GP.
- **xAPIC MMIO** (4 KiB page, every register 16-byte aligned, 32-bit accesses only; FP/SSE accesses or touching bytes 4–15 of a register are undefined; map uncached): `0x020` ID (bits 31:24), `0x030` Version (bits 7:0 version, 23:16 max LVT entry, bit 24 EOI-broadcast suppression supported), `0x080` TPR, `0x0A0` PPR, `0x0B0` EOI (write 0), `0x0D0` LDR, `0x0E0` DFR, `0x0F0` SVR, `0x100`–`0x170` ISR, `0x180`–`0x1F0` TMR, `0x200`–`0x270` IRR, `0x280` ESR, `0x2F0` LVT CMCI, `0x300`/`0x310` ICR low/high, `0x320` LVT Timer, `0x330` LVT Thermal, `0x340` LVT Perf, `0x350` LVT LINT0, `0x360` LVT LINT1, `0x370` LVT Error, `0x380` Initial Count, `0x390` Current Count, `0x3E0` Divide Configuration.
- **x2APIC:** CPUID.01H:ECX[21]. MSR = `0x800 + (MMIO offset >> 4)` (ID `0x802`, Version `0x803`, TPR `0x808`, EOI `0x80B`, SVR `0x80F`, ESR `0x828`, ICR `0x830` as one 64-bit MSR, LVT Timer `0x832`, LINT0 `0x835`, LINT1 `0x836`, Error `0x837`, Initial Count `0x838`, Current Count `0x839`, DCR `0x83E`, SELF IPI `0x83F`). No DFR (`0x80E`) and no `0x831`; reserved MSRs and writing reserved bits raise #GP. EOI and ESR: WRMSR of a non-zero value raises #GP, so write 0. WRMSR to x2APIC MSRs is not serializing: put `MFENCE; LFENCE` (or a serializing instruction) before it when earlier stores must be visible first. The x2APIC ID is 32-bit (`0x802`).
- **SVR:** bits 7:0 spurious vector, bit 8 APIC software enable, bit 9 focus checking disable, bit 12 EOI-broadcast suppression; reset `0x000000FF`. A spurious-vector interrupt must not be followed by EOI; never program an LVT or I/O APIC entry with the spurious vector.
- **LVT entry:** bits 7:0 vector, 10:8 delivery mode (000 fixed, 010 SMI, 100 NMI, 101 INIT, 111 ExtINT), bit 12 delivery status (RO), bit 13 polarity (0 high), bit 14 remote IRR (RO), bit 15 trigger (0 edge), bit 16 mask (1 = masked; reset value `0x00010000`), bits 18:17 timer mode (00 one-shot, 01 periodic, 10 TSC-deadline). Vectors 0–15 are illegal; LINT1 must be edge.
- **Timer:** DCR bits 0, 1, 3: 000 ÷2, 001 ÷4, 010 ÷8, 011 ÷16, 100 ÷32, 101 ÷64, 110 ÷128, 111 ÷1. Writing Initial Count starts the timer (writing the LVT alone does not); writing 0 stops it. The timer runs at the bus clock or the core crystal clock (CPUID 15H) ÷ DCR; it may stop in deep C-states unless CPUID.06H:EAX[2] (ARAT).
- **TSC-deadline:** CPUID.01H:ECX[24]; LVT mode 10b; IA32_TSC_DEADLINE MSR `0x6E0`; a non-zero write arms, 0 disarms, the timer fires when TSC ≥ deadline and clears the MSR. In xAPIC mode put `MFENCE` between the MMIO LVT write and the WRMSR; x2APIC needs none.
- **TSC:** invariant TSC is CPUID.80000007H:EDX[8]; it runs at a constant rate in all ACPI P-, C- and T-states, so the OS may use it for wall-clock time. RDTSC is not serializing. TSC MSR `0x10`. CPUID 15H: EAX denominator, EBX numerator (0 = not enumerated), ECX crystal Hz (0 = not enumerated); TSC Hz = ECX × EBX / EAX. CPUID 16H: EAX[15:0] base MHz, EBX[15:0] max MHz; for display only, "should not be used for any other purpose".
- **FXSAVE/FXRSTOR:** 512-byte area, 16-byte aligned (else #GP). Layout: FCW@0, FSW@2, FTW@4, FOP@6, FIP@8, FDP@16, MXCSR@24, MXCSR_MASK@28, ST0–ST7/MM0–7 at 32 + 16·i, XMM0–15 at 160 + 16·i; bytes 464–511 are for software. Use FXSAVE64 (REX.W) in 64-bit mode for 64-bit FIP/FDP. Requires CR4.OSFXSR (bit 9); CR4.OSXMMEXCPT is bit 10.
- **MXCSR:** bits 0–5 flags (IE, DE, ZE, OE, UE, PE), bit 6 DAZ, bits 7–12 masks, 14:13 rounding, bit 15 FTZ; reset `0x1F80`. Loading a bit not set in MXCSR_MASK raises #GP.
- **XSAVE:** CPUID.01H:ECX[26] XSAVE, ECX[27] OSXSAVE; enable with CR4.OSXSAVE (bit 18), then XSETBV ECX=0 writes XCR0 (bit 0 x87 always 1; bit 1 SSE; bit 2 AVX, which needs bit 1). CPUID 0DH.0: EDX:EAX supported user components; EBX size for the current XCR0; ECX size for all supported. CPUID 0DH.1: EAX[0] XSAVEOPT, EAX[1] XSAVEC and compacted XRSTOR, EAX[2] XGETBV ECX=1, EAX[3] XSAVES/XRSTORS/IA32_XSS; EBX compacted size. CPUID 0DH.i (i ≥ 2): EAX size, EBX standard-format offset, ECX[1] 64-byte alignment in compacted format.
- **XSAVE area:** 64-byte aligned (else #GP); legacy region 0–511 (FXSAVE layout); header 512–575 (XSTATE_BV @512, XCOMP_BV @520, bit 63 = compacted; bytes 528–575 must be 0); extended region from 576. XSAVE/XRSTOR take the instruction mask in EDX:EAX; RFBM = mask AND XCR0. Standard XRSTOR raises #GP if XSTATE_BV sets a bit not in XCR0 or header bytes 8–23 are non-zero; components with RFBM = 1 and XSTATE_BV = 0 are set to their initial state. A fresh context can therefore be an all-zero area with valid MXCSR, or XRSTOR from a zeroed header. Standard XRSTOR loads MXCSR when RFBM[1] or RFBM[2] is set; compacted XRSTOR with XSTATE_BV[1] = 0 sets MXCSR to `0x1F80`.
- **XSAVEOPT** may skip components it tracks as unmodified since the last XRSTOR from the same linear address (XRSTOR_INFO records CPL, VMX non-root, the area's linear address and XCOMP_BV), so a reused save-area address is a hazard for it.

**Extract, for M5 SMP on x64 (task #24: IPIs, TLB shootdown, per-CPU pointer, TSS; Vol. 3A §13.6, §13.12.9–11, §11.4, §5.10.4–5.10.5, §10.7, §3.4.4; Vol. 2 SWAPGS, RDGSBASE, LTR, INVLPG, PAUSE):**
- **ICR (xAPIC):** `0x300` low, `0x310` high; the IPI is sent by the write to the **low** dword, so write the high dword (destination) first. Low dword: bits 7:0 vector, 10:8 delivery mode (000 Fixed, 001 Lowest Priority (model-specific, avoid), 010 SMI, 100 NMI, 101 INIT, 110 Start-Up), bit 11 destination mode (0 physical, 1 logical), bit 12 **delivery status** (RO; 0 idle, 1 send pending: poll until 0 before the next IPI), bit 14 level (1 for everything except INIT de-assert), bit 15 trigger mode, bits 19:18 shorthand (00 none, 01 self, 10 all including self, 11 all excluding self). High dword: destination bits 63:56 (8-bit APIC ID in physical mode). Valid on current CPUs: shorthands self and all-including-self only with Fixed; level trigger with a shorthand is turned into edge. The low half of the ICR "may not be preserved" across the deepest C-states.
- **ICR (x2APIC):** one 64-bit MSR `0x830`, written once with WRMSR; same low-half layout **without** the delivery-status bit (no polling; reading the ICR is for debugging only); destination is bits 63:32 (32-bit x2APIC ID); `0xFFFFFFFF` broadcasts in both physical and logical mode. IPIs to a destination no CPU has may be dropped or misdelivered. Logical x2APIC ID (LDR `0x80D`, read-only) = `(x2APIC ID[19:4] << 16) | (1 << x2APIC ID[3:0])`. SELF IPI MSR `0x83F` (write-only, vector in bits 7:0; RDMSR #GP) = fixed, edge, self; WRMSR completion means it is in the IRR. The existing note applies: WRMSR to x2APIC MSRs is not serializing, so put `MFENCE; LFENCE` before the ICR write when the IPI announces data in memory.
- **INIT-SIPI-SIPI** (only for a CPU Limine did not start): INIT `0x000C4500` broadcast (all-excluding-self, level assert, INIT), wait 10 ms, SIPI `0x000C46VV` (VV = 4 KiB page number below 1 MiB, start address `0x000VV000`), wait 200 µs, second SIPI. SIPIs are not retried by hardware. Interrupt sources must be quiet from the INIT until the AP answers the last SIPI. Initial APIC ID = CPUID.01H:EBX[31:24] = CPUID.0BH:EDX[7:0]; CPUID.0BH:EDX gives the full 32-bit x2APIC ID in either mode; a firmware that enables CPUs with IDs ≥ 255 must hand over in x2APIC mode.
- **TLB invalidation:** INVLPG m (`0F 01 /7`, CPL 0) invalidates the TLB entries for m's page for the **current PCID**, global entries for that page in any PCID, and **all** paging-structure-cache entries for the current PCID; one INVLPG covers a large page; a non-canonical m makes it a NOP. MOV to CR3 (PCIDE = 0) flushes all non-global entries; toggling CR4.PGE flushes everything including globals. After changing a leaf entry, INVLPG each affected page; after changing a non-leaf entry, INVLPG every affected page (at least once even if none were present), or reload CR3 if no global pages are affected, or toggle CR4.PGE. No invalidation is needed for P 0→1 or A 0→1; R/W 0→1, U/S 0→1 and XD 1→0 without invalidation cause at most one spurious #PF per address. Never change a mapping's page size and its frame or attributes in one write: clear P, invalidate, then write the new entry. Frames unmapped from a range must not be reused until every invalidation is done; speculation may read the old range until then. Invalidations on one logical processor **may** also affect its hyper-thread sibling, but software cannot rely on it.
- **TLB shootdown** (§5.10.5): no hardware broadcast; the SDM's model is IPIs plus memory semaphores. Every logical processor using the modified paging structures must take part and do its own invalidation after the change; if the change is made before a barrier (or with none), the OS must keep the range unused until the invalidations finish or tolerate its use; freed frames may be reused only after all affected processors have completed their invalidations.
- **Per-CPU pointer:** IA32_FS_BASE `0xC0000100`, IA32_GS_BASE `0xC0000101`, IA32_KERNEL_GS_BASE `0xC0000102`; WRMSR of a non-canonical address to any of them #GP. SWAPGS (`0F 01 F8`, 64-bit mode, CPL 0) exchanges GS.base with IA32_KERNEL_GS_BASE, using no register or memory; #UD when CR4.FRED = 1 (FRED swaps GS itself). RDGSBASE/WRGSBASE (`F3 REX.W 0F AE /1` and `/3`; FS forms `/0`, `/2`) need CPUID.07H.0:EBX[0] FSGSBASE **and** CR4.FSGSBASE (bit 16), else #UD; they are allowed at CPL 3 once enabled, so enabling them hands user mode its own GS base (a security consideration for M7 onward). Limine leaves FS/GS bases 0 on every CPU.
- **TSS:** 64-bit mode has no hardware task switch, but a 64-bit TSS "must exist" and LTR must load it. Layout (104 bytes): reserved u32@0, RSP0 u64@4, RSP1@12, RSP2@20, reserved u64@28, IST1–IST7 u64@36 + 8·(n−1), reserved u64@92, reserved u16@100, I/O map base u16@102. Descriptor: 16 bytes in the GDT, type 9 (available) / 0xB (busy). LTR sets the busy bit with a locked write **into the GDT** and raises #GP(selector) if the descriptor is not an *available* TSS, so each CPU needs its own TSS and its own TSS descriptor (or the busy bit cleared before reuse), and the GDT must be writable at LTR time. Each CPU's RSP0 and IST stacks therefore live in that CPU's TSS. Limine base revision 6 hands over with TR base 0 limit 0 and no IDT.
- **PAUSE** (`F3 90`): spin-wait hint; avoids the memory-order-violation pipeline flush on loop exit and saves power; Intel recommends it in **every** spin-wait loop; its delay is finite and may be zero; it is a NOP on old processors.

**Extract, for M5 CPU topology on x64 (task #25; Vol. 1 ch. 21 "CPUID" leaf tables, Vol. 3A §11.9). In revision 093 the CPUID leaf tables live in Vol. 1 chapter 21; the Vol. 2A CPUID page only points there:**
- **Leaf 01H:** EBX[31:24] INITIAL_APIC_ID (8-bit); EBX[23:16] APIC_ID_SPACE = maximum addressable logical-processor IDs in the package (round up to a power of two), valid only when EDX[28] HTT = 1.
- **Leaf 04H** (deterministic cache parameters; valid if MAX_LEAF ≥ 4 and sub-leaf 0 EAX[4:0] ≠ 0; enumerate sub-leaves until EAX[4:0] = 0): EAX[4:0] type (0 none, 1 data, 2 instruction, 3 unified), EAX[7:5] level (from 1), bit 8 self-initialising, bit 9 fully associative, EAX[25:14] max addressable IDs of logical processors **sharing this cache** − 1, EAX[31:26] max addressable core IDs in the package − 1 (may saturate: use 0BH/1FH when they exist). EBX[11:0] line size − 1, EBX[21:12] partitions − 1, EBX[31:22] ways − 1, ECX sets − 1; size = product of the four (+1 each). EDX bit 0 WBINVD does not reach sharers' lower caches, bit 1 inclusive, bit 2 complex indexing. Caches shared by a set of CPUs: those whose APIC IDs agree after shifting right by ceil(log2(EAX[25:14] + 1)).
- **Leaf 0BH** (extended topology; valid if MAX_LEAF ≥ 0BH and sub-leaf 0 EBX[15:0] ≠ 0; enumerate until EBX[15:0] = 0, an invalid sub-leaf returns domain type 0 and EAX = EBX = 0): EAX[4:0] SHIFT_COUNT = bits to shift the x2APIC ID right to reach the next higher domain; EBX[15:0] logical processors in the next domain, "for display only: software must not use it to enumerate topology"; ECX[7:0] sub-leaf; ECX[15:8] domain type: 1 logical processor, 2 core (package is implied above the last sub-leaf); EDX = this CPU's full 32-bit x2APIC ID. For a CPU without SMT the logical-processor shift may be 0 or 1.
- **Leaf 1FH** (V2 extended topology): same register layout as 0BH, "a preferred superset": check for 1FH first. Domain types 1 logical processor, 2 core, 3 module, 4 tile, 5 die, 6 die group; 0 invalid, 7–255 reserved. Ordered lowest to highest; unknown domain types must be treated as extensions of the last known one, and the numeric values are not ordered (a future domain between core and module gets a value > 6).
- **Decoding an x2APIC ID (§11.9.4):** SMT_ID = ID & ((1 << shift[0]) − 1); CORE_ID = (ID >> shift[0]) & ((1 << (shift[core] − shift[0])) − 1); PACKAGE_ID = ID >> shift[last]. IDs need not be contiguous (Table 11-4: package 1 starts at x2APIC ID `0x10`). Intel assumes symmetric packages for the algorithm.
- **Hybrid parts:** CPUID.07H.00H:EDX[15] HYBRID. **Leaf 1AH** (valid if MAX_LEAF ≥ 1AH and EAX ≠ 0; sub-leaf 0 only; per logical processor): EAX[31:24] CORE_TYPE `0x20` Intel Atom (E-core), `0x40` Intel Core (P-core), `0x10`/`0x30` reserved; EAX[23:0] native model ID. The SDM says the core type identifies only the microarchitecture: "its numeric value has no significance" and implies no other attribute, so a scheduler must not rank cores by it.

## Intel ICH9 datasheet, 82093AA I/O APIC and 8259A PIC datasheets

- **What:** Intel I/O Controller Hub 9 (ICH9) Family Datasheet, document 316972-004 (August 2008), which documents the 8259 PIC, 8254 PIT, port 61h, I/O APIC and ACPI PM timer of the chipset QEMU q35 emulates; Intel 82093AA I/O APIC datasheet, order 290566-001 (May 1996); Intel 8259A PIC datasheet, order 231468-003 (December 1988).
- **Version:** as given. Retrieved 2026-12-17.
- **Archived:** `research/local/intel-ich9-316972-004/`, `research/local/intel-82093aa-290566-001/`, `research/local/intel-8259a-231468-003/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://www.intel.com/content/dam/doc/datasheet/io-controller-hub-9-datasheet.pdf`. Intel's own URLs for the 82093AA (`https://www.intel.com/design/chipsets/datashts/29056601.pdf`) and 8259A now redirect to an HTML page, so those two are copies of the Intel PDFs from MIT's course reading list: `https://pdos.csail.mit.edu/6.828/2018/readings/ia32/ioapic.pdf` and `https://pdos.csail.mit.edu/6.828/2018/readings/hardware/8259A.pdf`.

**Extract, for masking the legacy PIC, programming the I/O APIC and the PIT calibration fallback:**
- **8259 ports:** master command `0x20`, data `0x21`; slave command `0xA0`, data `0xA1`; ELCR edge/level at `0x4D0`/`0x4D1`. Remap and mask: ICW1 `0x11` to `0x20` and `0xA0` (bit 4 = ICW1, bit 0 = ICW4 needed, bit 1 = 0 cascade); ICW2 vector base (bits 7:3) to `0x21` and `0xA1`; ICW3 `0x04` to `0x21` (slave on IRQ2), `0x02` to `0xA1` (slave ID 2); ICW4 `0x01` (8086 mode, normal EOI) to both; then OCW1 `0xFF` to `0x21` and `0xA1` masks every line (masking IRQ2 also masks the slave). ICW1 itself clears the mask register, so the masks go last. Remap first, so a spurious interrupt cannot land on an exception vector: the 8259A raises a "default IR7" (no ISR bit set) if an IR line drops before the first INTA; the slave's equivalent is IRQ15. Non-specific EOI = OCW2 `0x20`.
- **8254 PIT:** counters at `0x40`–`0x42`, control word at `0x43`: bits 7:6 counter (11 = read-back), 5:4 access (00 latch, 01 LSB, 10 MSB, 11 LSB then MSB), 3:1 mode (000 mode 0 "out signal on end of count", 001 one-shot, x10 rate generator, x11 square wave, 100/101 strobes), bit 0 BCD. Input clock 1.193 MHz, period 838 ns (ICH9 text; 1.193182 MHz = 14.31818 MHz ÷ 12 is derived, not stated). Write the control word before the count; send the count's bytes in the declared order.
- **Port `0x61`** (NMI_SC): bit 0 TIM_CNT2_EN (gate for counter 2), bit 1 SPKR_DAT_EN, bit 5 TMR2_OUT_STS (counter 2 OUT, read-only). Bits 7:4 are read-only status and must be written as 0. Polled calibration: set bit 0, clear bit 1, control word `0xB0` (counter 2, LSB/MSB, mode 0, binary), write the count to `0x42`, then poll bit 5. That OUT rises at terminal count in mode 0 comes from the 8254 datasheet, which was not archived: unverified here.
- **I/O APIC:** IOREGSEL (index, bits 7:0) at base + `0x00`, IOWIN (32-bit data) at base + `0x10`; ICH9 adds an EOI register at base + `0x40` (write the vector to clear Remote IRR). Default base `0xFEC00000`. Indirect registers: `0x00` ID (bits 27:24), `0x01` Version (bits 7:0 version, 23:16 maximum redirection entry = pins − 1), `0x10 + 2n` / `0x11 + 2n` redirection entry n low / high. Entry: bits 7:0 vector, 10:8 delivery mode (000 fixed, 001 lowest priority, 010 SMI, 100 NMI, 101 INIT, 111 ExtINT), bit 11 destination mode (0 physical), bit 12 delivery status (RO), bit 13 polarity (0 high, 1 low), bit 14 remote IRR (RO), bit 15 trigger (0 edge, 1 level), bit 16 mask, bits 63:56 destination (physical mode: APIC ID; 82093AA uses bits 59:56 only); ICH9 bits 55:48 extended destination ID (RO). Access one dword at a time; write the high half before unmasking in the low half (ordering is a practice, unverified).
- **ACPI PM timer (ICH9 PM1_TMR):** PMBASE + 8, 24-bit TMR_VAL at 3.579545 MHz; bit 22 falling sets TMROF_STS every 2.3435 s.

## TI PC16550D UART datasheet

- **What:** Texas Instruments PC16550D Universal Asynchronous Receiver/Transmitter with FIFOs, SNLS378C (June 1995, revised May 2015).
- **Version:** SNLS378C. Retrieved 2026-12-17.
- **Archived:** `research/local/ti-pc16550d-snls378c/` (not committed: the licence does not permit redistribution)
- **Origin:** TI's own `https://www.ti.com/lit/ds/symlink/pc16550d.pdf` returned 404 to automated requests; the archived file is the TI-produced Rev. C PDF from `https://www.cs.unc.edu/~porter/courses/comp630/ref/PC16550D.pdf`.

**Extract, for COM1 and the riscv64 NS16550A receive interrupt:**
- Registers (offset × `reg-shift` on DT systems; COM1 at I/O `0x3F8`): 0 RBR (read) / THR (write) with LCR.DLAB = 0, DLL with DLAB = 1; 1 IER with DLAB = 0, DLM with DLAB = 1; 2 IIR (read) / FCR (write); 3 LCR (bit 7 DLAB); 4 MCR; 5 LSR; 6 MSR; 7 SCR. (The datasheet's Table 2 lists MCR as A2..A0 = 000; the register summary and every PC put it at offset 4: the table is a typo.)
- IER: bit 0 ERBFI received data available (and, in FIFO mode, character timeout), bit 1 ETBEI, bit 2 ELSI line status, bit 3 EDSSI modem status.
- IIR: bit 0 = 0 when an interrupt is pending. Bits 3:1 (bit 3 FIFO mode only): 011 receiver line status (highest; cleared by reading LSR), 010 received data available (cleared by reading RBR until below the trigger level), 110 character timeout (no FIFO activity for 4 character times with at least one byte; cleared by reading RBR), 001 THR empty, 000 modem status (cleared by reading MSR). Bits 7:6 set when FIFOs are enabled.
- FCR: bit 0 enable FIFOs (must be 1 when writing the other bits), bit 1 clear RX FIFO, bit 2 clear TX FIFO, bit 3 DMA mode, bits 7:6 RX trigger 00 = 1, 01 = 4, 10 = 8, 11 = 14 bytes.
- MCR: bit 0 DTR, bit 1 RTS, bit 2 OUT1, bit 3 OUT2, bit 4 loopback. The datasheet calls OUT2 a user-designated output only; that PC boards gate the COM IRQ line with OUT2 is a platform convention not stated in any archived source (unverified). QEMU's 16550 does not gate on OUT2 and resets MCR to OUT2 set (`hw/char/serial.c`). Set it anyway on x64.
- LSR: bit 0 DR (data ready), 1 OE, 2 PE, 3 FE, 4 BI, 5 THRE, 6 TEMT, 7 error in RX FIFO.

## Arm GIC architecture specifications (GICv3/v4 and GICv2)

- **What:** Arm Generic Interrupt Controller Architecture Specification, GIC architecture versions 3 and 4 (IHI 0069, issue H.c, "GICv3.3 and v4.2", published 2026-12-15); ARM Generic Interrupt Controller Architecture Specification version 2.0 (IHI 0048B.b, 2013, republished 2020-06-30). Both non-confidential Arm documents.
- **Version:** IHI0069H.c; IHI0048B.b. Retrieved 2026-12-17.
- **Archived:** `research/local/arm-gic-v3-v4-ihi0069hc/`, `research/local/arm-gic-v2-ihi0048bb/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://developer.arm.com/documentation/ihi0069/hc` (PDF via `https://documentation-service.arm.com/static/6b21a2f9a1e90e2fe4c5472a`); `https://developer.arm.com/documentation/ihi0048/bb` (PDF via `https://documentation-service.arm.com/static/5f8ff196f86e16515cdbf969`).

**Extract, for the arm64 GIC driver (GICv2 and GICv3, ACPI or DT):**
- INTIDs: 0–15 SGI, 16–31 PPI, 32–1019 SPI, 1020–1023 special (1023 = spurious, no interrupt pending), 1056–1119 extended PPI and 4096–5119 extended SPI (GICv3.1), 8192+ LPI. Version from `GICD_PIDR2` (offset `0xFFE8`) bits 7:4: 1 GICv1, 2 GICv2, 3 GICv3, 4 GICv4 (same field in `GICR_PIDR2`).
- **Distributor (both versions):** `0x000` CTLR, `0x004` TYPER, `0x008` IIDR, `0x080` IGROUPR<n>, `0x100` ISENABLER<n>, `0x180` ICENABLER<n>, `0x200` ISPENDR, `0x280` ICPENDR, `0x300` ISACTIVER, `0x380` ICACTIVER, `0x400` IPRIORITYR<n> (one byte per INTID, byte-accessible), `0x800` ITARGETSR<n> (GICv2 and GICv3 without affinity routing; one byte per INTID, a CPU bit mask; 0–31 read-only), `0xC00` ICFGR<n> (2 bits per INTID; bit 2x+1: 0 level, 1 edge), `0xF00` SGIR (GICv2). GICv3 adds `0x6100`–`0x7FD8` IROUTER<n> at `0x6000 + 8n` for SPIs (bits 39:32 Aff3, 31 Interrupt_Routing_Mode (1 = any PE), 23:16 Aff2, 15:8 Aff1, 7:0 Aff0).
- `GICD_TYPER`: ITLinesNumber bits 4:0, max SPI INTID = 32·(N+1) − 1; CPUNumber 7:5; SecurityExtn bit 10; ESPI bit 8; IDbits 23:19.
- `GICD_CTLR` GICv3: with a single Security state (DS = 1): bit 0 EnableGrp0, bit 1 EnableGrp1, bit 4 ARE, bit 6 DS, bit 31 RWP (write pending: poll until 0 after changing CTLR or ICENABLER). Non-secure view with two Security states: bit 0 EnableGrp1 (when ARE_NS = 0), bit 1 EnableGrp1A, bit 4 ARE_NS, bit 31 RWP. Secure view: 0 EnableGrp0, 1 EnableGrp1NS, 2 EnableGrp1S, 4 ARE_S, 5 ARE_NS, 6 DS, 7 E1NWF.
- `GICD_CTLR`/`GICC_CTLR` GICv2 without Security Extensions (or Secure copy): bit 0 EnableGrp0, bit 1 EnableGrp1; GICC_CTLR bit 3 FIQEn (0 = Group 0 signalled as IRQ), bit 4 CBPR, bit 9 EOImode. Non-secure GICC_CTLR: bit 0 EnableGrp1, bit 9 EOImodeNS.
- **GICv2 CPU interface (MMIO):** `0x00` CTLR, `0x04` PMR, `0x08` BPR, `0x0C` IAR (bits 9:0 INTID, 12:10 source CPU for SGIs), `0x10` EOIR, `0x14` RPR, `0x18` HPPIR, `0x1C` ABPR, `0x20` AIAR, `0x24` AEOIR, `0xFC` IIDR, `0x1000` DIR. IAR reads 1023 when nothing is pending or the interface is disabled.
- **GICv3 Redistributor:** one per PE; frames RD_base (64 KiB) then SGI_base (64 KiB), plus VLPI_base and a reserved frame in GICv4 (`GICR_TYPER.VLPIS` = 1), so the stride is `0x20000` or `0x40000`, unless DT `redistributor-stride` says otherwise. RD_base: `0x0000` CTLR, `0x0004` IIDR, `0x0008` TYPER (64-bit: Aff3–Aff0 in bits 63:32 for matching against MPIDR, Processor_Number 23:8, bit 4 Last = last redistributor in this region, bit 1 VLPIS, bit 0 PLPIS), `0x0014` WAKER (bit 1 ProcessorSleep, bit 2 ChildrenAsleep: to bring a PE's redistributor up, clear ProcessorSleep and wait until ChildrenAsleep reads 0), `0xFFE8` PIDR2. SGI_base: `0x0080` IGROUPR0, `0x0100` ISENABLER0, `0x0180` ICENABLER0, `0x0200` ISPENDR0, `0x0280` ICPENDR0, `0x0300` ISACTIVER0, `0x0380` ICACTIVER0, `0x0400`–`0x041C` IPRIORITYR (SGI/PPI), `0x0C00` ICFGR0 (SGI), `0x0C04` ICFGR1 (PPI). PPIs (timer, INTID 27) are enabled here, not in the distributor.
- **GICv3 CPU interface system registers** (from Arm's register pages, `S<op0>_<op1>_C<CRn>_C<CRm>_<op2>`): ICC_SRE_EL1 `S3_0_C12_C12_5` (bit 0 SRE: 1 = use system registers; bits 1 DFB, 2 DIB), ICC_PMR_EL1 `S3_0_C4_C6_0` (bits 7:0 priority mask; `0xFF` lets all through), ICC_IGRPEN1_EL1 `S3_0_C12_C12_7` (bit 0 Enable), ICC_IAR1_EL1 `S3_0_C12_C12_0` (INTID bits 23:0), ICC_EOIR1_EL1 `S3_0_C12_C12_1`, ICC_BPR1_EL1 `S3_0_C12_C12_3` (bits 2:0), ICC_CTLR_EL1 `S3_0_C12_C12_4` (bit 0 CBPR, bit 1 EOImode: 0 = EOIR also deactivates, 10:8 PRIbits, 13:11 IDbits, 15 A3V, 18 RSS, 19 ExtRange), ICC_DIR_EL1 `S3_0_C12_C11_1`. At EL2, ICC_*_EL1 accesses trap unless ICC_SRE_EL2.SRE = 1. Group 1 Non-secure interrupts need IGROUPR bit = 1 (and IGRPMODR = 0); with DS = 1, IGROUPR = 1 is Group 1.

**Extract, for M5 IPIs on arm64 (task #24: SGIs and per-CPU interfaces):**
- **SGIs** are INTIDs 0–15, always edge-triggered (GICv3 `GICR_ICFGR0` and GICv2 `GICD_ICFGR0` read-only for SGIs). Arm recommends, with two Security states, INTIDs 0–7 for Non-secure and 8–15 for Secure use.
- **GICv3 (affinity routing):** a PE sends a Group 1 SGI by writing **ICC_SGI1R_EL1** (field layout and encoding in the A-profile registers entry). Targets are `Aff3.Aff2.Aff1.<TargetList>`, TargetList bit n = the PE whose Aff0 = n (or `RS·16 + n` when range selection is supported); one write reaches at most 16 PEs of one Aff3.Aff2.Aff1 cluster, so a kernel groups targets by cluster. IRM = 1 sends to all participating PEs except self. Bits of TargetList naming no PE are ignored. When `GICD_TYPER.RSS` or `ICC_CTLR_EL1.RSS` is 0, Arm "strongly recommends" Aff0 values 0–15 only. Table 12-14: a Non-secure EL1/EL2 write to ICC_SGI1R_EL1 is delivered to a target where the SGI is Non-secure Group 1; where it is Group 0, it is delivered only if `GICD_CTLR.DS` = 1 (or GICR_NSACR permits). The receiver acknowledges through ICC_IAR1_EL1, which in GICv3 carries **no source-PE ID**: the sender must leave its identity in memory if the receiver needs it.
- **Ordering:** a DSB guarantees the last value written to ICC_SGI0R_EL1/ICC_SGI1R_EL1/ICC_ASGI1R_EL1 is observed by the Redistributor (§12.1.6). The spec does not state how prior *memory* stores are ordered before the system-register write; a DSB (ISHST or stronger) between the stores and the `msr` is the safe reading but is not stated here (unverified).
- **Redistributor per CPU:** `GICR_TYPER` (RD_base + `0x0008`, 64-bit): Aff3 bits 63:56, Aff2 55:48, Aff1 47:40, Aff0 39:32 — compare with the CPU's MPIDR_EL1 affinity to find its own redistributor; Processor_Number bits 23:8 (also the GICD_ITARGETSR index when affinity routing is off); bit 4 Last ends a contiguous region; bit 1 VLPIS selects the 0x40000 stride. Each CPU wakes its own redistributor (GICR_WAKER as above) and enables its SGIs/PPIs in its own SGI_base frame, so every AP repeats the per-CPU half of GIC initialisation (plus ICC_SRE_EL1, ICC_PMR_EL1, ICC_IGRPEN1_EL1 in its own CPU interface).
- **GICv2:** `GICD_SGIR` (`0xF00`, write-only): bits 25:24 TargetListFilter (00 = CPUTargetList, 01 = all except self, 10 = self only, 11 reserved), bits 23:16 CPUTargetList (bit n = CPU interface n; 0 with filter 00 sends nothing), bit 15 NSATT (Security Extensions only; a Non-secure write sends only to targets where the SGI is Group 1, whatever bit 15 says), bits 3:0 SGIINTID. At most 8 CPU interfaces. Whether GICD_SGIR works while the distributor is disabled is IMPLEMENTATION DEFINED.
- GICv2 banking: per-CPU copies of the SGI/PPI registers (`GICD_IGROUPR0`, `ISENABLER0`, `ICENABLER0`, `ISPENDR0`, `ICPENDR0`, `ISACTIVER0`, `ICACTIVER0`, `IPRIORITYR0–7`, `ITARGETSR0–7`), and each CPU has its own CPU interface at the same GICC address. `GICD_ITARGETSR0–7` are read-only and any byte returns the **reading CPU's own interface bit**: this is how a CPU learns its CPU interface number (needed for CPUTargetList and for SPI targets). SGI pending state cannot be changed through ISPENDR/ICPENDR (use `GICD_SPENDSGIR`/`CPENDSGIR`).
- GICv2 acknowledge: GICC_IAR bits 12:10 carry the **source CPU** of an SGI, and the EOIR write must contain the same CPUID and INTID: write back the whole value read from IAR.

## Arm A-profile system registers (DDI 0601, 2026-09) and Base System Architecture 1.3

- **What:** the AArch64 register pages from "Arm A-profile Architecture Registers" (DDI 0601, release 2026-09) for CNTFRQ_EL0, CNTVCT_EL0, CNTV_CTL_EL0, CNTV_CVAL_EL0, CNTV_TVAL_EL0, CNTP_CTL_EL0, CNTKCTL_EL1, CNTHCTL_EL2, CPACR_EL1, FPCR, FPSR, HCR_EL2, the ICC registers above, and for M5 MPIDR_EL1, TPIDR_EL1, TPIDR_EL2 and ICC_SGI1R_EL1; and the Arm Base System Architecture 1.3 (DEN0094F, 2026-12-07). The full Arm ARM (DDI 0487N.a), a 132 MB PDF, was not downloaded for M4: DDI 0601 is the register chapter of the same architecture release in per-register form. For M5 it is archived (see the Arm Architecture Reference Manual entry).
- **Version:** DDI0601 2026-09; DEN0094F (BSA 1.3). Retrieved 2026-12-17. The M5 pages retrieved 2026-12-17 from the same release.
- **Archived:** `research/local/arm-sysreg-ddi0601-2026-09/` (one HTML page per register), `research/local/arm-bsa-den0094f/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://developer.arm.com/documentation/ddi0601/2026-09/AArch64-Registers` (pages fetched as JSON from `https://documentation-service.arm.com/documentation/ddi0601/2026-09/<slug>`); `https://developer.arm.com/documentation/den0094/f` (PDF via `https://documentation-service.arm.com/static/6b17dbe23c59a124795fbce0`).

**Extract, for the arm64 generic timer and FP/SIMD state:**
- Encodings: CNTFRQ_EL0 `S3_3_C14_C0_0` (bits 31:0 counter Hz, set by firmware), CNTVCT_EL0 `S3_3_C14_C0_2`, CNTV_CTL_EL0 `S3_3_C14_C3_1`, CNTV_CVAL_EL0 `S3_3_C14_C3_2`, CNTV_TVAL_EL0 `S3_3_C14_C3_0`, CNTP_CTL_EL0 `S3_3_C14_C2_1`, CNTKCTL_EL1 `S3_0_C14_C1_0`, CPACR_EL1 `S3_0_C1_C0_2`, FPCR `S3_3_C4_C4_0`, FPSR `S3_3_C4_C4_1`.
- CNTV_CTL_EL0: bit 0 ENABLE, bit 1 IMASK, bit 2 ISTATUS (RO; valid only when enabled). The interrupt is asserted when ISTATUS = 1 and IMASK = 0; it stays asserted until CVAL moves past the count or the timer is masked or disabled. Fields reset UNKNOWN: write CTL before relying on it.
- CNTV_TVAL_EL0: write sets CVAL = CNTVCT + signed 32-bit value; read returns CVAL − CNTVCT (UNKNOWN if disabled). Condition met when CNTVCT − CVAL ≥ 0.
- **VHE:** when HCR_EL2.E2H (bit 34) is 1 and the kernel runs at EL2, `CNTV_CTL_EL0`/`CNTV_CVAL_EL0`/`CNTV_TVAL_EL0` access the EL2 virtual timer (CNTHV_*_EL2), CNTP_* access CNTHP_*_EL2, CNTVCT_EL0 reads the physical count without CNTVOFF, and CPACR_EL1 accesses CPTR_EL2. The EL2 virtual timer's interrupt is PPI 28 (and EL2 physical is 26), not 27/30. Limine may enter arm64 at EL2 with VHE (see `.learnings/limine-arm64-entry-state.md`), so the timer INTID depends on the entry EL.
- BSA PPI assignments (recommended, GICv2–v4): 30 EL1 non-secure physical timer (CNTP), 27 EL1 virtual timer (CNTV), 26 EL2 physical (CNTHP), 28 EL2 virtual (CNTHV, Armv8.1+), 29 secure physical (CNTPS), 20 secure EL2 physical, 19 secure EL2 virtual, 25 GIC maintenance, 23 PMU. Firmware tables may differ; software that assumes these values must still prefer the tables.
- CNTKCTL_EL1: bit 0 EL0PCTEN, bit 1 EL0VCTEN, bit 8 EL0VTEN, bit 9 EL0PTEN (EL0 access to counters and timers).
- CPACR_EL1.FPEN bits 21:20: 00 and 10 trap FP/SIMD at EL1 and EL0, 01 traps EL0 only, 11 traps nothing. ZEN bits 17:16 (SVE), SMEN bits 25:24 (SME) take precedence.
- FPCR: bits 0 FIZ, 1 AH, 2 NEP (FEAT_AFP), 8–12 IOE/DZE/OFE/UFE/IXE, 15 IDE, 19 FZ16, 22–23 RMode, 24 FZ, 25 DN, 26 AHP. FPSR: bits 0–4 IOC/DZC/OFC/UFC/IXC, 7 IDC, 27 QC. Both are 64-bit registers accessed by MRS/MSR.

**Extract, for M5 SMP on arm64 (task #24: CPU identity, per-CPU pointer, SGIs):**
- **MPIDR_EL1** `S3_0_C0_C0_5` (RO, 64-bit): Aff3 bits 39:32, bit 31 RES1, U bit 30 (1 = uniprocessor system), MT bit 24, Aff2 23:16, Aff1 15:8, Aff0 7:0; bits 63:40 and 29:25 RES0. `{Aff3, Aff2, Aff1, Aff0}` is unique per PE in the system, so the affinity value (bits 39:32 and 23:0, i.e. `mpidr & 0xFF00FFFFFF`) is the CPU's hardware ID; this is also the form Limine reports. MT = 1 means PEs differing only in Aff0 are "very interdependent" in performance (SMT-like); the field explicitly does **not** say multithreading exists, so topology must come from PPTT or the DT cpu-map, not MT alone. Read at EL1 with EL2 enabled, the register returns **VMPIDR_EL2** (the hypervisor's value).
- **TPIDR_EL1** `S3_0_C13_C0_4` (RW, 64-bit, UNKNOWN at reset, unused by the PE, not accessible at EL0): the per-CPU pointer for code at EL1. **TPIDR_EL2** `S3_4_C13_C0_2`: same for EL2. Under VHE (`HCR_EL2.E2H` = 1, kernel at EL2) the `TPIDR_EL1` encoding still accesses TPIDR_EL1 itself (its access pseudocode has no E2H redirection, unlike CPACR_EL1 or the timer registers), so either register works at EL2; a kernel that can run at EL1 or EL2 can use TPIDR_EL1 in both.
- **ICC_SGI1R_EL1** `S3_0_C12_C11_5` (write-only, 64-bit): Aff3 bits 55:48, RS 47:44 (range selector, TargetList[n] = Aff0 `RS·16 + n`; RES0 unless ICC_CTLR_EL1.RSS = 1), IRM bit 40 (0 = Aff3.Aff2.Aff1.TargetList, 1 = all PEs except self; affinity fields and TargetList RES0 then), Aff2 39:32, INTID 27:24 (SGI 0–15), Aff1 23:16, TargetList 15:0. Accesses at EL1 trap to EL1 when ICC_SRE_EL1.SRE = 0, and to EL2 when HCR_EL2.IMO/FMO or ICH_HCR_EL2.TC is set.

## AAPCS64 (Arm Procedure Call Standard for AArch64), 2026Q3

- **What:** `aapcs64.rst` from Arm's `abi-aa` repository, CC-BY-SA-4.0 with a patent clause (`LICENSE` and `TRADEMARK_NOTICE` kept beside it).
- **Version:** release tag `2026Q3` (commit `a1b53459479e88f3492ca9b11a161313764ab138`). Retrieved 2026-12-17.
- **Archived:** `research/sources/arm-abi-aa-2026Q3/`
- **Origin:** `https://github.com/ARM-software/abi-aa/blob/2026Q3/aapcs64/aapcs64.rst`

**Extract, for the arm64 trap stubs (which V registers a call preserves):**
- v8–v15 are callee-saved, but only their low 64 bits (d8–d15); v0–v7 and v16–v31 are caller-saved. An interrupt or exception stub that calls managed code must therefore save all 32 Q registers (or at least v0–v7, v16–v31 and the high halves of v8–v15) plus FPCR and FPSR.
- FPSR (IDC, IXC, UFC, OFC, DZC, IOC, QC) is not preserved across calls. FPCR is global: exception-control bits 8–12, RMode 22–23, FZ 24, AH and FIZ (0–1) may be changed only by specific support functions; NEP (bit 2) must be 0 at public interfaces; other bits are reserved.

**Extract, for M5 task #23 (the arm64 voluntary context switch, a function call):**
- Callee-saved, so a switch routine called like a function must save and restore exactly: x19–x28, x29 (FP), SP, and the low 64 bits of v8–v15 (d8–d15). "All 64 bits of each value stored in r19-r29" are preserved. x30 (LR) is the return address the switch returns through, so it is saved as the resume point. Everything else (x0–x17, v0–v7, v16–v31, the high halves of v8–v15, FPSR, NZCV) may be clobbered by the call: "The N, Z, C and V flags are undefined on entry to and return from a public interface."
- x18 is the platform register: either reserved by the platform ABI (for example for a thread pointer) or "an additional Caller-saved register"; the platform must say which. Portable hand-written assembly "should avoid it entirely", and treating it as callee-saved is not enough when the platform reserves it.
- FPCR is "a global register": its control fields (exception enables 8–12, RMode 22–23, FZ 24, AH/FIZ 0–1) change only through support functions that change global state, NEP (bit 2) must be 0 at every public interface, other bits are reserved. A switch between threads that all keep the default FPCR need not save it; a per-thread FPCR must be saved by the switch. FPMR (FP8 modes, beta) is caller-saved.
- Stack: "SP mod 16 = 0" at all times during a thread's execution (universal constraint), not only at calls; a new thread's initial SP must be 16-byte aligned. With SME, ZA, ZT0 and PSTATE.SM/ZA and TPIDR2_EL0 have their own rules (dotOS does not enable SME).

## Arm PrimeCell UART (PL011) TRM, r1p5

- **What:** the Programmers Model and interrupt sections of the ARM PrimeCell UART (PL011) Technical Reference Manual (DDI 0183G, r1p5), saved as one HTML file.
- **Version:** DDI0183G (r1p5). Retrieved 2026-12-17.
- **Archived:** `research/local/arm-pl011-ddi0183g/` (not committed: the licence does not permit redistribution)
- **Origin:** `https://developer.arm.com/documentation/ddi0183/g` (topics `programmers-model/*` and `functional-overview/interrupts/*`, fetched from `https://documentation-service.arm.com/documentation/ddi0183/g/<slug>`).

**Extract, for the arm64 PL011 receive interrupt:**
- Offsets: `0x000` DR (bits 7:0 data; 8 FE, 9 PE, 10 BE, 11 OE on read), `0x004` RSR/ECR, `0x018` FR, `0x020` ILPR, `0x024` IBRD, `0x028` FBRD, `0x02C` LCR_H (bit 4 FEN enables the FIFOs), `0x030` CR (reset `0x0300`), `0x034` IFLS (reset `0x12`: RX and TX at half full), `0x038` IMSC, `0x03C` RIS, `0x040` MIS, `0x044` ICR (write-only), `0x048` DMACR.
- FR: bit 3 BUSY, 4 RXFE (RX empty), 5 TXFF, 6 RXFF, 7 TXFE; reset RXFE = TXFE = 1.
- IMSC/RIS/MIS/ICR share bit positions: 0 RIMIM, 1 CTSMIM, 2 DCDMIM, 3 DSRMIM, 4 RX (RXIM), 5 TX, 6 RT (receive timeout), 7 FE, 8 PE, 9 BE, 10 OE. In IMSC a 1 **enables** (unmasks) the interrupt; reset is all 0. Write 1 to ICR to clear.
- RX interrupt: with FIFOs on, asserted when the RX FIFO reaches the IFLS trigger level, cleared by reading below it or via ICR; with FIFOs off, asserted on each byte. RT interrupt: the RX FIFO is not empty and no data arrives for 32 bit periods; cleared by emptying the FIFO or writing ICR bit 6. Enable both RXIM and RTIM, or a short burst below the trigger level never interrupts.

## RISC-V PLIC specification 1.0.0

- **What:** `riscv-plic.adoc`, RISC-V Platform-Level Interrupt Controller Specification, CC-BY-4.0 (`LICENSE` kept beside it).
- **Version:** tag `1.0.0` (commit `f8ec1b7e9b1a92c34af8e0ab7eb33838813785a3`, 2023-03-12). Retrieved 2026-12-17.
- **Archived:** `research/sources/riscv-plic-1.0.0/`
- **Origin:** `https://github.com/riscv/riscv-plic-spec/blob/1.0.0/riscv-plic.adoc`

**Extract, for the riscv64 PLIC driver:**
- Map: priority of source n at `4·n` (source 0 does not exist; 1–1023); pending bits at `0x1000` (32 sources per word); enable bits for context c at `0x2000 + 0x80·c` (32 per word); threshold for context c at `0x200000 + 0x1000·c`, claim/complete at `0x200004 + 0x1000·c`. Up to 15872 contexts.
- Priority 0 means never interrupt; 1 is lowest; ties go to the lowest ID. The PLIC masks interrupts whose priority is ≤ the context's threshold (threshold 0 lets every non-zero priority through).
- Claim: read claim/complete; it returns the highest-priority pending ID for the context (0 = none) and clears its pending bit; it ignores the threshold. Complete: write the claimed ID back; the PLIC does not check it, and ignores an ID not enabled for the context. The gateway forwards no new request from that source until completion.
- A context is one privilege mode of one hart; notifications appear in `mip`/`sip` MEIP/SEIP. Context numbering is platform-defined: the DT `interrupts-extended` order gives it (see the Linux bindings and QEMU entries; on QEMU virt under TCG, context 2h is hart h M-mode and 2h + 1 is hart h S-mode).

## RISC-V Advanced Interrupt Architecture (AIA) 1.0

- **What:** the ratified AIA specification's LaTeX sources for the APLIC (`AdvPLIC.tex`), the IMSIC (`IMSIC.tex`), the AIA CSRs (`CSRs.tex`) and, for M5, the interprocessor-interrupt chapter (`IPIs.tex`), CC-BY-4.0 (`LICENSE` kept beside them).
- **Version:** tag `1.0` (commit `f24dd483d50e6a1448116dcf88b8b08e0863512c`, 2023-06-30). Retrieved 2026-12-17; `IPIs.tex` retrieved 2026-12-17 from the same tag.
- **Archived:** `research/sources/riscv-aia-1.0/`
- **Origin:** `https://github.com/riscv/riscv-aia/tree/1.0/doc/src`

**Extract, for the riscv64 APLIC (direct and MSI mode) and IMSIC drivers:**
- **APLIC domain registers** (one control region per domain): `0x0000` domaincfg (bits 31:24 read-only `0x80`, bit 8 IE, bit 2 DM (0 direct, 1 MSI), bit 0 BE; reset IE = 0); `0x0004 + 4·(i−1)` sourcecfg[i], i = 1–1023 (bit 10 D = delegated to child, then bits 9:0 child index; else bits 2:0 SM: 0 inactive, 1 detached, 4 Edge1 rising, 5 Edge0 falling, 6 Level1 high, 7 Level0 low); `0x1BC0`/`0x1BC4` mmsiaddrcfg/h and `0x1BC8`/`0x1BCC` smsiaddrcfg/h (root machine domain only); `0x1C00` setip[0–31], `0x1CDC` setipnum, `0x1D00` in_clrip[], `0x1DDC` clripnum, `0x1E00` setie[], `0x1EDC` setienum, `0x1F00` clrie[], `0x1FDC` clrienum, `0x2000` setipnum_le, `0x2004` setipnum_be, `0x3000` genmsi, `0x3004 + 4·(i−1)` target[i]. An inactive source has read-only-zero pending, enable and target.
- **target[i]:** direct mode: bits 31:18 hart index, bits 7:0 IPRIO (1 … 2^IPRIOLEN − 1; writing 0 stores 1; smaller = higher priority, ties to the lower source). MSI mode: bits 31:18 hart index, 17:12 guest index (0 = supervisor file), 10:0 EIID (the identity the MSI sets in the IMSIC). Changing DM leaves every target UNSPECIFIED: rewrite them.
- **IDC (direct mode):** from offset `0x4000`, 32 bytes per hart index: `0x00` idelivery (1 = deliver), `0x04` iforce, `0x08` ithreshold (sources with priority number ≥ P are blocked; 0 = none blocked), `0x18` topi, `0x1C` claimi (bits 25:16 source, 7:0 priority; reading claimi clears that source's pending bit; 0 = spurious and clears iforce). Supervisor domain interrupts appear as `sip`.SEIP. In direct mode a level source's pending bit simply follows the wire.
- **MSI address** (machine domain): g = (hart index >> LHXW) & (2^HHXW − 1); h = hart index & (2^LHXW − 1); address = (Base PPN | g << (HHXS + 12) | h << LHXS) << 12. Supervisor domain: same with the smsiaddrcfg Base PPN and LHXS, the machine-level hart index, and `| guest index` inside the parentheses. Software may set these only in the root domain, so an S-mode kernel relies on what firmware locked in (or on the DT IMSIC description).
- **Level sources in MSI mode:** the APLIC clears pending when it sends the MSI and ignores the source until the wire drops. Before returning, the handler must either re-check the wire via in_clrip and loop, or write the source number to setipnum (which re-pends it only if still asserted). This matters for the NS16550A, which is level-triggered.
- **IMSIC:** one interrupt file per hart per privilege level, each a 4 KiB page: `0x000` seteipnum_le (write identity i to set pending bit i), `0x004` seteipnum_be. Identities 1 … N, N = 64k − 1, 63 ≤ N ≤ 2047; lower identity = higher priority. Files of hart h at A + h·2^C (C ≥ 12), with guest files contiguous after each supervisor file (S, G1, G2 …) and groups at g·2^E.
- **IMSIC CSRs (S-mode):** `siselect` `0x150`, `sireg` `0x151`, `stopei` `0x15C`, `stopi` `0xDB0`. siselect values: `0x70` eidelivery (0 off, 1 on, `0x40000000` = let a PLIC/APLIC deliver instead; reset to `0x40000000` if supported), `0x72` eithreshold (identities ≥ P blocked; 0 = none), `0x80`–`0xBF` eip0–63, `0xC0`–`0xFF` eie0–63. On RV64 only even-numbered eip/eie exist (each covers 64 identities); an odd number raises illegal instruction.
- **stopei:** bits 26:16 identity, 10:0 priority (same value). Any write claims (clears the pending bit of) the identity currently shown; so `csrrw rd, stopei, x0` reads and claims in one instruction, then `rd >> 16` is the identity. 0 = nothing pending.
- If Smstateen is implemented, `mstateen0` bits 60 (siselect/sireg), 59 (other AIA state) and 58 (IMSIC state, stopei) must be set by M-mode for S-mode access.

**Extract, for M5 IPIs on riscv64 with `aia=aplic-imsic` (task #24):**
- `IPIs.tex`: with IMSICs, an IPI is sent by **writing an identity number to the target hart's interrupt file**, exactly like an MSI: a naturally aligned 32-bit store of identity i (little-endian) to `seteipnum_le` at offset `0x000` of the target hart's S-level interrupt-file page (address per hart as in the IMSIC bullet above). It arrives as a supervisor **external** interrupt (`scause` 9, claimed through `stopei`), not as a software interrupt. The identity must be enabled in the target's `eie` and `eidelivery` must be 1.
- On a machine with IMSICs but no other software-interrupt mechanism, MSIP/MSIE are hardwired to 0; SBI `sbi_send_ipi` may still work (firmware emulates it), so the SBI path stays a valid fallback.
- Ordering: a write to an interrupt file takes effect "eventually, but not necessarily immediately"; writes to one file take effect in global memory order. The spec advises a **FENCE before each store that sends an MSI-IPI**, because the IMSIC is a separate device and memory stores (the request the IPI announces) are otherwise not ordered before the device write. Reads of `seteipnum_le` return 0; other sizes, misaligned accesses and AMOs are not supported.
- The AIA spec reserves no identity for IPIs; identities are per interrupt file and software picks them. Linux's choice (identity 1) is in the Linux IMSIC entry.

## Linux devicetree bindings (v7.3) and the Devicetree Specification v0.4

- **What:** Linux kernel DT binding schemas: `interrupt-controller/arm,gic.yaml`, `arm,gic-v3.yaml`, `sifive,plic-1.0.0.yaml`, `riscv,aplic.yaml`, `riscv,imsics.yaml`, `riscv,cpu-intc.yaml`, `timer/arm,arch_timer.yaml`, `riscv/cpus.yaml`, `riscv/extensions.yaml`, `serial/pl011.yaml`, `serial/arm,sbsa-uart.yaml`, and for M5 `arm/cpus.yaml` and `cpu/cpu-capacity.txt` (file names flattened with `_`), each with its SPDX line (`GPL-2.0`, `GPL-2.0-only OR BSD-2-Clause`, or `GPL-2.0 OR MIT`; the three licence texts are kept). `cpu-capacity.txt` has no SPDX line, so the kernel's default GPL-2.0 applies. Also chapter 2 ("Devicetree Basics") of the Devicetree Specification v0.4, Apache-2.0 (`LICENSE`, `NOTICE`, `license.rst` kept). The generic interrupt binding is no longer a Linux file (it moved to the dt-schema project), so the specification's chapter is the source for `interrupts`, `interrupt-parent`, `interrupts-extended` and `#interrupt-cells`. `cpu/cpu-topology.txt` and `numa.txt` are no longer in Linux v7.3 either: they moved to dt-schema as `cpu-map.yaml` and `numa-distance-map-v1.yaml` (see the dt-schema entry), although `cpu-capacity.txt` and QEMU's comments still cite the old names.
- **Version:** Linux tag `v7.3` (commit `c03c1a14507dfaf8b856c2608f9ac216021fc222`); devicetree-specification tag `v0.4`. Retrieved 2026-12-17.
- **Archived:** `research/sources/devicetree-spec-v0.4/` (the specification chapter) and `research/sources/linux-v7.3-dt-bindings/cpu_cpu-capacity.txt` (a prose binding), with their licences. The YAML schemas are binding code: **linked, not archived**, at the pinned origin below (their names above use `_` for `/`; `serial/8250.yaml` too).
- **Origin:** `https://github.com/torvalds/linux/tree/v7.3/Documentation/devicetree/bindings`; `https://github.com/devicetree-org/devicetree-specification/blob/v0.4/source/chapter2-devicetree-basics.rst`.

**Extract, for the DT path on arm64 and riscv64:**
- Generic: `interrupt-parent` (phandle; default is the DT parent) and `interrupts` (specifiers whose size is the parent's `#interrupt-cells`); `interrupts-extended` = list of `<phandle specifier…>` and overrides `interrupts`; an `interrupt-controller` property marks a controller.
- GICv2: compatible `arm,cortex-a15-gic`, `arm,gic-400`, `arm,cortex-a7-gic`, … ; `reg` = distributor, CPU interface, then optional GICH and GICV. GICv3: compatible `arm,gic-v3`; `reg` = GICD, then one range per redistributor region (`#redistributor-regions`, default 1), then optional GICC, GICH, GICV; optional `redistributor-stride` (multiple of 64 KiB).
- GIC specifier: `#interrupt-cells` = 3 (4 for GICv3 with PPI partitions). Cell 1 type: 0 SPI, 1 PPI (GICv3 also 2 extended SPI, 3 extended PPI). Cell 2 number within the type: INTID = number + 32 for SPI, + 16 for PPI. Cell 3 flags bits 3:0: 1 rising edge, 2 falling edge (not for SPI), 4 level high, 8 level low (not for SPI); GICv2 bits 15:8 PPI CPU mask.
- Arch timer: compatible `arm,armv8-timer` (with `arm,armv7-timer`); `interrupts` in order: secure physical (if EL3), non-secure physical, virtual, EL2 physical, EL2 virtual (FEAT_VHE). Optional `interrupt-names` `sec-phys`, `phys`, `virt`, `hyp-phys`, `hyp-virt`. `clock-frequency` only for broken firmware; normally read CNTFRQ_EL0.
- PL011: compatible `arm,pl011`, `arm,primecell`; one `reg`, one `interrupts`. SBSA UART: `arm,sbsa-uart`.
- NS16550A (from the local `8250.yaml`): compatible `ns16550a` (others include `ns16550`, `ns16750`); `reg` 1 item; `interrupts` 1 item; `clock-frequency` or `clocks` required; `reg-shift` (register offsets are shifted left by it), `reg-io-width` (access size in bytes), `reg-offset`.
- RISC-V hart interrupt controller: each `cpu` node has child `interrupt-controller` with compatible `riscv,cpu-intc`, `#interrupt-cells` = 1; cells 1 = S software, 5 = S timer, 9 = S external (QEMU also uses 11 = M external). `timebase-frequency` (the `time` CSR rate) lives in `/cpus`, not in each `cpu`. `riscv,isa-extensions` strings include `"sstc"`, `"ssaia"` and `"smaia"`.
- PLIC: compatible `sifive,plic-1.0.0` (QEMU: `"sifive,plic-1.0.0", "riscv,plic0"`, deprecated, QEMU only); `#address-cells` 0; `riscv,ndev` = number of sources (valid 1 … ndev). `interrupts-extended` lists the contexts in context order: entry k is context k; `-1` marks an absent context. The cell after each cpu-intc phandle (9 or 11) says whether the context is S- or M-mode, which is how a kernel finds its own S-mode context.
- APLIC: compatible `qemu,aplic` or vendor, plus `riscv,aplic`; `#interrupt-cells` = 2 (QEMU writes `<source 4>`: source number then flags); `riscv,num-sources` (1–1023). A direct-mode domain has `interrupts-extended` = harts (IDC i ↔ entry i, or `riscv,hart-indexes`); an MSI-mode domain has `msi-parent` pointing at an IMSIC node; both present = either mode. `riscv,children` and `riscv,delegation` (child phandle, first, last source) describe delegation done by firmware.
- IMSIC: compatible `qemu,imsics` or vendor, plus `riscv,imsics`; `#interrupt-cells` = 0; `msi-controller`; `#msi-cells` = 0; `reg` = one range per group; `interrupts-extended` = the harts (cell 9 for the S-level node, 11 for M); `riscv,num-ids`; `riscv,guest-index-bits` (0–7, default 0), `riscv,hart-index-bits` (0–15, default from the hart count), `riscv,group-index-bits` (0–7), `riscv,group-index-shift`. MSI target address = group index | hart index | guest index | 12 zero bits.

**Extract, for M5 CPU topology on arm64 (task #25):**
- `arm/cpus.yaml`: on ARMv8 64-bit, a `cpu` node's `reg` is the MPIDR_EL1 affinity: with `/cpus` `#address-cells` = 2, cell 1 bits 7:0 = MPIDR[39:32] (Aff3) and cell 2 bits 23:0 = MPIDR[23:0]; with 1 cell, bits 23:0 = MPIDR[23:0]; every other bit 0. So `reg` never carries the MT or U bits. `enable-method` is `psci` or `spin-table` (with `cpu-release-addr`).
- `capacity-dmips-mhz` (optional u32 per `cpu` node): relative performance in DMIPS/MHz, normalised to the highest in the system (example: 1024 for a big cluster, 578 for a little one). All-or-nothing: if any CPU lacks it, every CPU gets the default capacity. The OS scales it by each CPU's maximum frequency when cpufreq exists (example: 578 × 850 / 1100 ≈ 446).

## QEMU v10.2.1 machine sources

- **What:** QEMU source files that fix the test machines' facts, GPL-2.0: `hw/arm/virt.c`, `include/hw/arm/virt.h`, `include/hw/arm/bsa.h`, `hw/riscv/virt.c`, `include/hw/riscv/virt.h`, `include/hw/intc/riscv_aplic.h`, `include/hw/intc/riscv_imsic.h`, `hw/i386/pc.c`, `include/hw/i386/pc.h`, `include/hw/southbridge/ich9.h`, `hw/acpi/core.c`, `include/hw/acpi/acpi.h`, `hw/char/serial.c`; and for M5 topology `hw/core/machine-smp.c`, `hw/core/numa.c` (MIT), `include/hw/boards.h`, `hw/i386/x86.c` (MIT), `include/hw/i386/topology.h` (MIT), `target/i386/cpu.c` and `target/i386/cpu.h` (LGPL-2.1-or-later; `COPYING.LIB` kept), `hw/riscv/numa.c`, `hw/arm/boot.c`, `target/arm/cpu.c`, `target/arm/helper.c`, `include/hw/intc/arm_gic.h`, `include/hw/intc/arm_gicv3_common.h` (path `/` flattened to `_`). Each file's own licence notice is kept.
- **Version:** tag `v10.2.1` (commit `2d3df8abca265c9bcc9e438d691d561592060998`). Retrieved 2026-12-17.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule). Also read there: `hw/i386/pc_q35.c`, `hw/i386/acpi-build.c`, `hw/acpi/aml-build.c`, `hw/arm/virt-acpi-build.c`, `include/hw/timer/hpet.h`, `include/hw/intc/riscv_aclint.h`, `hw/core/machine.c` and `hw/riscv/virt-acpi-build.c`.
- **Origin:** `https://github.com/qemu/qemu/tree/v10.2.1` (mirror of `https://gitlab.com/qemu-project/qemu`).

**Extract, for the M4 tests on QEMU:**
- **arm `virt`:** GICD `0x08000000` (64 KiB), GICv2 GICC `0x08010000`, GICv2m `0x08020000`, ITS `0x08080000`, GICv3 redistributors `0x080A0000` (size `0xF60000`); UART0 (PL011, `arm,pl011`) `0x09000000`, size 4 KiB, SPI 1 = **INTID 33**, level high. Timer PPIs (`bsa.h`): 30 EL1 physical, 27 EL1 virtual, 26 EL2 physical, 28 EL2 virtual (present only when the CPU has it), 29 secure; DT cells are INTID − 16, flags level high (`GIC_FDT_IRQ_FLAGS_LEVEL_HI`), plus a CPU mask on GICv2. `gic-version` unset (`NOSEL`) gives GICv2 if the accelerator supports it and there are at most 8 CPUs, else GICv3; `max` picks v4 > v3 > v2. The ACPI GTDT (revision 3) uses the INTIDs directly with flags 0 (level, active high) and always-on set on the EL1 physical timer; the SPCR is revision 2, PL011 type 3, GIC bit, GSI 33.
- **riscv `virt`:** PLIC at `0x0C000000` (priority `0x0`, pending `0x1000`, enable `0x2000` + `0x80`·ctx, context `0x200000` + `0x1000`·ctx); APLIC M-level `0x0C000000`, S-level `0x0D000000` (size `0x4000 + 32·harts` rounded to 16 KiB); IMSIC M files `0x24000000`, S files `0x28000000`, one 4 KiB page per hart (times 2^guest-bits with `aia-guests`), group stride 16 MiB; UART0 (ns16550a, `reg` size `0x100`, `clock-frequency` 3686400, no `reg-shift` property, so byte-spaced registers) `0x10000000`, **IRQ 10** (`UART0_IRQ`); VirtIO IRQs 1–8, RTC 11, PCIe 32–35. 96 sources, 3 priority bits, 255 MSI identities. `aia=` accepts `none` (PLIC, default), `aplic` (APLIC direct mode) and `aplic-imsic` (APLIC in MSI mode plus IMSICs); `aia-guests` sets guest files. Under TCG the PLIC's `interrupts-extended` lists (hart, 11) then (hart, 9) for each hart, so context 2h is M-mode and 2h + 1 is S-mode; under KVM only S-mode contexts. In `aplic`/`aplic-imsic` mode the UART's `interrupts` is `<10 4>` with 2 cells. `timebase-frequency` is 10 MHz (`RISCV_ACLINT_DEFAULT_TIMEBASE_FREQ`, in the local `riscv_aclint.h`) under TCG.
- **x86 `q35`/`pc`:** `hpet` machine property defaults to on when built with HPET (`pcms->hpet_enabled = true`); `hpet=off` removes it. HPET at `0xFED00000` (1 KiB), 10 ns period (100 MHz), 3 timers minimum; on q35 the HPET's interrupt capability mask is `0xff0104` (IRQ 2, 8, 16–23). PM timer: 3.579545 MHz, 24-bit (`acpi_pm_tmr_get` masks `0xffffff`); the FADT (revision 3) gives `PM_TMR_BLK` = PM I/O base + 8, `PM_TMR_LEN` 4 and does not set TMR_VAL_EXT. The emulated 16550 raises its IRQ from IIR alone (no OUT2 gate).

**Extract, for the M5 topology tests on QEMU (task #25):** what each test machine reports for `-smp 8,sockets=1,cores=4,threads=2`, and what `-numa` adds.
- **`-smp` parsing (`machine-smp.c`):** a level the machine does not support (clusters, modules, dies …) may not be > 1, but **threads and cores are accepted on every machine**, including riscv `virt`, which then ignores them. The product of the levels must equal `maxcpus`. Missing values are derived, preferring cores over sockets (machine types from 6.2). `has_clusters` records whether `clusters=` was given explicitly.
- **x86 APIC IDs (`include/hw/i386/topology.h`, `hw/i386/x86.c`):** field widths are ceil(log2(count)) for threads, cores, modules and dies, packed from bit 0 upwards; CPU index i gets thread i % threads, core (i / threads) % cores. For `8,sockets=1,cores=4,threads=2`: SMT width 1, core width 2, package offset 3, so APIC IDs are 0–7 = CPU index. With 3 cores they would not be contiguous (core width 2 still).
- **x86 `-cpu max` under TCG (what `build/run.sh` uses) is `AuthenticAMD`** (`max_x86_cpu_initfn` sets the AMD vendor when the accelerator gave none), model "QEMU TCG CPU version …", and TCG cannot offer **TopologyExtensions** (not in `TCG_EXT3_FEATURES`; QEMU warns "This family of AMD CPU doesn't support hyperthreading(2)" when threads > 1). It reports (derived from `cpu_x86_cpuid`, not observed):
  - leaf 1: EBX[31:24] = APIC ID, EBX[23:16] = 8 (AMD gets the thread count, Intel 2^package offset), EDX HTT set, 8000_0001 ECX CmpLegacy set (not for Intel vendors);
  - **leaf 4: all zero** for an AMD vendor (`x-vendor-cpuid-only`, default on), as AMD's manual reserves it;
  - leaf 0BH: sub-leaf 0 EAX 1, EBX 2, ECX `0x100`; sub-leaf 1 EAX 3, EBX 8, ECX `0x201`; sub-leaf 2 EAX 0, EBX 0, ECX `0x002`; EDX = APIC ID throughout;
  - leaf 1FH: only exists when dies or modules > 1 (or `x-force-cpuid-0x1f=on`), and only raises MAX_LEAF for Intel vendors. Otherwise MAX_LEAF is below 1FH and, by the Intel rule QEMU follows, a query returns the highest basic leaf's data: check MAX_LEAF first;
  - 8000_0008 ECX = `0x3007` (ApicIdSize 3, NC 7); zero for Intel vendors;
  - 8000_001D and 8000_001E **are answered although TopologyExtensions is 0** (the extended max leaf reaches 8000_0021h because of TCG's 8000_0021 features): legacy AMD caches L1d 64 KiB 2-way, L1i 64 KiB, L2 512 KiB 16-way, each shared by 2 (NumSharingCache 1), L3 16 MiB 16-way shared by 8 (7, die scope = package here); 8000_001E EAX = APIC ID, EBX = `0x100 | core` (2 threads per compute unit), ECX = 0 (node 0, 1 node per package). A driver that honours TopologyExtensions must fall back to leaf 0BH and 8000_0008.
  - With `-cpu max,vendor=GenuineIntel` instead, leaf 4 is filled: L1d/L1i/L2 EAX[25:14] = 1 (2 sharers), L3 = 7, EAX[31:26] = 3 (4 cores); 8000_0008 ECX = 0. QEMU implements no leaf 1AH and never sets the hybrid bit.
- **q35 ACPI:** **no PPTT** (`hw/i386/acpi-build.c` builds none), so x64 topology comes only from CPUID. With `-numa`, SRAT revision 1 lists **every possible CPU** (`maxcpus`), each enabled, as type 0 (APIC ID < 255) or type 2 (x2APIC); memory affinity entries cut out the 640 KiB–1 MiB hole and the below-4 GiB PCI hole, then pad with all-zero disabled entries up to nodes + 2, then a hot-pluggable entry for device memory if any. SLIT appears only when `-numa dist,…` is given (`have_numa_distance`). q35 also enables a NUMA node by itself when memory hotplug is configured (`-m …,slots=n,maxmem=…`), which then produces an SRAT with no `-numa` option.
- **`-numa` rules (`hw/core/numa.c`):** current q35 and arm `virt` machine types reject `-numa node,mem=`; use `-object memory-backend-ram,id=m0,size=…` and `-numa node,nodeid=0,cpus=0-3,memdev=m0`. Node IDs must be dense from 0 and their memory must sum to `-m`. CPUs not named in any `-numa node,cpus=` get the board default (x86 and arm: socket ID % nodes; riscv: index / (cpus / nodes)), with a deprecation warning if some CPUs were named. Distances are symmetric unless both directions are given; self is 10.
- **arm `virt` MPIDR (`virt_cpu_mp_affinity`, `arm_build_mp_affinity`):** Aff0 = index % 16 with GICv3 (% 8 with GICv2), Aff1 = index / 16 (or / 8); **the MT bit (24) is never set and threads do not appear in MPIDR**; bit 31 is set (`mpidr_read_val`). `-smp` topology reaches the guest only through the PPTT and the DT `cpu-map`. DT `cpu@N` unit addresses are the CPU index, while `reg` is the MPIDR; `#address-cells` is 2 only if some CPU has Aff3.
- **arm `virt` PPTT** (`build_pptt` in the local `hw/acpi/aml-build.c`, revision 2, omitted only for old machine types with `no_cpu_topology`): processor nodes only, **no cache structures**. Order: a root node (flags `0x11` physical package + identical, parent 0, ID 0), then per socket a node (`0x11`, parent = root, ID = socket), a cluster node (`0x10`) only when `clusters=` was given, then per core a node (`0x10`, ID = core) and per thread a leaf (`0x0E`: ID valid, thread, leaf; ID = CPU index). Without threads, the leaf is the core (`0x0A`). So `8,sockets=1,cores=4,threads=2` gives 14 nodes of 20 bytes: root at offset 36, socket at 56, then core/thread/thread triples. Two nested nodes carry the physical-package flag (root and socket). Leaf IDs are CPU indexes, matching the MADT GICC `Uid`.
- **arm `virt` DT `cpu-map`** (written unless `no_cpu_topology`): `/cpus/cpu-map/socket<s>/cluster<c>/core<k>/thread<t>` when threads > 1, else `/cpus/cpu-map/socket<s>/cluster<c>/core<k>`, each leaf with `cpu = <&cpu@N>`. `cluster0` is always present, even without `clusters=`. With `-numa`: every `cpu` node gets `numa-node-id`, each node with memory gets its own `/memory@…` with `numa-node-id` (`hw/arm/boot.c`), and `/distance-map` (`numa-distance-map-v1`) appears only with `-numa dist`. In ACPI mode the same `-numa` gives SRAT revision 3 (one GICC Affinity per possible CPU, UID = index; memory from the RAM base node by node) and SLIT only with `-numa dist`.
- **riscv `virt` DT:** `/cpus/cpu-map/cluster<n>/core<i>`, where **cluster n is the NUMA node** ("socket" in QEMU's code, at most 4: `VIRT_SOCKETS_MAX`) and i the hart's index within it. `-smp` sockets, cores and threads are ignored: `8,sockets=1,cores=4,threads=2` without `-numa` gives `cluster0/core0`–`core7` and no thread level. With `-numa`, `numa-node-id` goes on each `cpu`, `memory` and per-node interrupt controller (each node gets its own PLIC or APLIC and CLINT/ACLINT; the UART stays on node 0's controller, VirtIO moves to node 1's and PCIe to node 2's when those nodes exist), `/distance-map` only with `-numa dist`, and each node's harts must be contiguous. riscv `-numa node,mem=` is still accepted (deprecated). Under ACPI (`hw/riscv/virt-acpi-build.c`, local) there is **no PPTT**; `-numa` gives SRAT revision 3 with RINTC Affinity (type 7) entries and SLIT only with `-numa dist`.

## dotnet/runtime 11.0.1: Interlocked, Volatile and the .NET memory model

- **What:** RyuJIT, ILC and CoreLib sources that decide how `System.Threading.Interlocked` and `System.Threading.Volatile` compile, plus the runtime's memory-model specification, from `dotnet/runtime`, MIT licence (`LICENSE.TXT` beside them). JIT: `namedintrinsiclist.h`, `importercalls.cpp` (whole file: `lookupNamedIntrinsic`, `impIntrinsic`), `importer.cpp` (the `volatile.` prefix), `lower.cpp`, `codegenxarch.cpp`, `codegenarm64.cpp`, `codegenarmarch.cpp`, `codegenriscv64.cpp`, `emitriscv64.cpp`, `instrsriscv64.h`, `instr.h`. ILC: `EcmaMethod.cs`, `CorInfoImpl.cs`. CoreLib: `Volatile.cs`, `Interlocked.cs` (the shared `src/libraries` file) and `Interlocked.NativeAot.cs` (renamed from `src/coreclr/nativeaot/System.Private.CoreLib/src/System/Threading/Interlocked.cs`), `RuntimeImports.cs`. Spec: `Memory-model.md`.
- **Version:** tag `v11.0.1`, commit `ee358105ac01d75539f3b08a5afd8230664af4ff`, the pinned ILCompiler. Retrieved 2026-12-17.
- **Archived:** `research/sources/dotnet-runtime-v11.0.1/Memory-model.md` (the specification, with `LICENSE.TXT`). The source files are **linked, not archived**, at the pinned origin below.
- **Origin:** `https://github.com/dotnet/runtime/tree/v11.0.1`: `src/coreclr/jit/`, `src/coreclr/tools/Common/TypeSystem/Ecma/EcmaMethod.cs`, `src/coreclr/tools/Common/JitInterface/CorInfoImpl.cs`, `src/libraries/System.Private.CoreLib/src/System/Threading/{Volatile,Interlocked}.cs`, `src/coreclr/nativeaot/System.Private.CoreLib/src/System/{Threading/Interlocked.cs,Runtime/RuntimeImports.cs}`, `docs/design/specs/Memory-model.md`.

**Extract, for M5 task #27 (spinlocks and atomics in `DotOS.Corlib`), as built by `build/lib/ilc.sh` (`--instruction-set:x86-64-v2|armv8-a|base,-optimistic`, `-O`):**
- **How a method becomes a JIT intrinsic.** ILC sets `CORINFO_FLG_INTRINSIC` on any method carrying an attribute whose namespace is `System.Runtime.CompilerServices` and name `IntrinsicAttribute` (`EcmaMethod.cs`; `CorInfoImpl.getMethodAttribsInternal`); it does not check the module, so the corlib's own `internal sealed class IntrinsicAttribute` qualifies. The JIT then maps the method by **namespace, class and method name only** (`lookupNamedIntrinsic`): namespace must start with `System` and the rest be `.Threading`; class `Interlocked` with methods `And`, `Or`, `CompareExchange`, `Exchange`, `ExchangeAdd`, `MemoryBarrier`; class `Volatile` with `Read`, `Write`, `ReadBarrier`, `WriteBarrier`. Overloads are told apart by the signature's return/argument type, not by name. `Interlocked.Increment`, `Decrement`, `Add` and `Read` are **not** recognised: CoreLib marks them `[Intrinsic]` but writes them as calls to `ExchangeAdd`/`CompareExchange` (NativeAOT: `Increment(ref int) => ExchangeAdd(ref location, 1) + 1`; `ExchangeAdd` is `private`).
- **Must-expand rule.** An `[Intrinsic]` method whose body calls itself non-virtually is must-expand (`impIntrinsic`: `mustExpand = gtIsRecursiveCall(method) && !virtual`). If the JIT then cannot expand it for the type and target, it emits a call to `CORINFO_HELP_THROW_NOT_IMPLEMENTED` (`impUnsupportedNamedIntrinsic`; the `assert` before it is debug-only), which ILC maps to `ThrowHelpers.ThrowNotImplementedException`: a release ILC build compiles silently and throws at run time. All ten Threading intrinsics are "better to expand" even under minopts. A non-recursive `[Intrinsic]` body is the fallback when expansion declines.
- **Which bodies are self-recursive in CoreLib 11.0.1.** NativeAOT `Interlocked.cs`: `CompareExchange(ref int,…)`, `CompareExchange(int*,…)` and `Exchange(ref int,…)` on x86/x64/arm64/riscv64; `CompareExchange(ref long,…)` and `Exchange(ref long,…)` on x64/arm64/riscv64. Shared `Interlocked.cs`: `Exchange`/`CompareExchange` for `byte` and `ushort` **only on x86/x64/arm64** (riscv64 uses a 32-bit CAS loop on the aligned word), and `MemoryBarrier() => MemoryBarrier()`. `Volatile.ReadBarrier()`/`WriteBarrier()` are self-recursive. `Interlocked.And`/`Or` (int, long) and `ExchangeAdd` are **not**: their bodies are `CompareExchange` loops. `Volatile.Read`/`Write` bodies are not recursive: they read a `volatile` field of a one-field struct (`VolatileInt32` etc.) through `Unsafe.As`, which compiles to the same `GTF_IND_VOLATILE` node. `Volatile.Read(ref long)` on 32-bit falls back to `Interlocked.CompareExchange(ref l, 0, 0)`.
- **Expansion limits (`impIntrinsic`).** `CompareExchange`/`Exchange`/`ExchangeAdd`: size must be ≤ pointer size; on riscv64 also ≥ 4 bytes (x64 and arm64 accept 1 and 2 bytes for `Exchange`/`CompareExchange`); the `object` overloads expand only when the stored value is the constant `null` or a frozen object (otherwise a write barrier is needed and the body calls the native `RhpCheckedLockCmpXchg`/`RhpCheckedXchg`, `RuntimeImports.cs`). `And`/`Or`: `int` and `long` only, and **on arm64 only when `InstructionSet_Atomics` (FEAT_LSE, Armv8.1) is available**: with `armv8-a` they are not expanded and run their CAS-loop body. Small comparands are zero-extended first.
- **x64 code (`codegenxarch.cpp`).** `ExchangeAdd` → `lock xadd`; `Exchange` → `xchg` (implicitly locked, no prefix); `CompareExchange` → `lock cmpxchg`; `And`/`Or` with unused result → `lock and`/`lock or [m], r`, with used result → a `lock cmpxchg` loop through `rax`. `MemoryBarrier` → `lock or dword [rsp], 0` (not `mfence`). `ReadBarrier`/`WriteBarrier` emit nothing (they only stop compiler reordering). Volatile loads and stores are plain `mov` (no codegen case: TSO).
- **arm64 without LSE (`codegenarm64.cpp`), dotOS's case.** `ExchangeAdd`/`Exchange`: `retry: ldaxr{b,h} t,[a]; (add s,t,v); stlxr{b,h} w,s,[a]; cbnz w,retry; dmb ish`. `CompareExchange`: `retry: ldaxr t,[a]; cmp t,c (or cbnz t for comparand 0); b.ne fail; stlxr w,v,[a]; cbnz w,retry; fail: dmb ish`. Signed small results are re-extended (`sxtb`/`sxth`). With LSE: `ldaddal`, `swpal{b,h}`, `casal{b,h}`, `ldsetal` (Or), `mvn` + `ldclral` (And), no trailing `dmb`; the JIT never uses the zero register as their destination (that weakens the ordering). Barriers: `MemoryBarrier` → `dmb ish`; `ReadBarrier` → `dmb ishld`; `WriteBarrier` → `dmb ish` (the JIT "cannot emit BARRIER_STORE_ONLY better than BARRIER_FULL on arm64"); adjacent barriers with no memory access between merge.
- **arm64 volatile accesses (`codegenarmarch.cpp genGetVolatileLdStIns`).** Integer load with the address in a register → `ldar{b,h}` (`ldapr` with FEAT_RCPC, `ldapur` with RCPC2 and an `[reg, #simm9]` address); otherwise (contained address, floating-point register, unaligned) → plain `ldr` then `dmb ishld`. Volatile float loads are rewritten as integer loads plus a bit-cast so `ldar` can be used (`lower.cpp`). Integer store with the address in a register → `stlr{b,h}`; otherwise `dmb ish` then `str` (the comment: `ishst` is too weak because later loads could pass it).
- **riscv64 (`codegenriscv64.cpp`, `emitriscv64.cpp`).** `ExchangeAdd`/`Exchange`/`And`/`Or` (4 or 8 bytes) → one `amoadd`/`amoswap`/`amoand`/`amoor` `.w`/`.d` with **both ordering bits set** (`code |= 0b11 << 25`: "all atomics are seq. consistent"). `CompareExchange` (4/8 bytes; an `int` comparand is `sext.w`-extended first) → `retry: lr.{w,d} (bits 0b11<<25) t,(a); bne t,c,fail; sc.{w,d} (bits 0b10<<25) e,v,(a); bnez e,retry; fail:` with **no fence after**. Barriers: `fence` with `imm & 0xff` in bits 27:20: `MemoryBarrier` = `0x33` `fence rw,rw`; `ReadBarrier` = `0x23` `fence r,rw`; `WriteBarrier` = `0x31` `fence rw,w`. **Volatile load = `fence rw,rw` then the load, nothing after; volatile store = `fence rw,rw` then the store.**
- **Two riscv64 hazards found by reading the code (not yet observed in a disassembly).** (1) The RISC-V A extension puts `rl` at bit 25 and `aq` at bit 26 (`src/unpriv/images/wavedrom/atomic-mem.edn` of the archived ISA release; see the RISC-V unprivileged entry). The JIT's `sc` gets `0b10 << 25` = bit 26, so it is encoded **`sc.w.aq`/`sc.d.aq`, not the `.rl` its comment intends**; the JIT's own disassembler also swaps the two names, so a JIT dump prints `.rl` while `objdump` should print `.aq`. The ISA says SC.aq gives no ordering beyond a plain SC, so `CompareExchange` is `lr.aqrl … sc`: acquire plus release-before, but later loads may be performed before the SC's store, which is weaker than the full fence `Memory-model.md` promises for `Interlocked`. (2) A volatile load has its fence **before** it, so later loads and stores may be performed before it: under RVWMO `Volatile.Read` is not an acquire. A ticket lock that spins with `Volatile.Read(ref nowServing)` therefore needs `Volatile.ReadBarrier()` (`fence r,rw`) after the spin on riscv64, or the lock should use its own assembly. AMOs (`amoadd.aqrl` for taking a ticket) are fine.
- **`volatile.` IL prefix** (`importer.cpp`): `CEE_VOLATILE` sets `PREFIX_VOLATILE`, which `impPrefixFlagsToIndirFlags` turns into `GTF_IND_VOLATILE` on the following load/store (also allowed on `ldsfld`/`stsfld`), so a C# `volatile` field access compiles exactly like `Volatile.Read`/`Write` above. Volatile loads and stores are never coalesced (`lower.cpp`). On arm64 and riscv64, storing a reference to a possibly mutable frozen object is made volatile (release) by lowering.
- **The .NET memory model (`Memory-model.md`).** Aligned accesses to primitives up to pointer size, and to references, are atomic; `Interlocked` and `Volatile` are atomic regardless of platform. Volatile read = acquire (no later read or write may be executed ahead of it); volatile write = release; `Volatile.ReadBarrier` orders all prior reads before all later accesses; `Volatile.WriteBarrier` orders all prior accesses before all later writes; `Interlocked.*` and `Thread.MemoryBarrier` are full fences. Volatility implies neither atomicity nor promptness. Data-dependent reads are ordered; storing an object reference is a release for that object's contents. The runtime assumes coherent, multi-copy-atomic, ordinary memory: "there is no specific support for operating with incoherent memory, device memory or similar", so `Volatile` is not an MMIO primitive. Speculative writes and introduced reads are forbidden; adjacent non-volatile accesses to one location may be coalesced and unused reads removed, so a spin loop must use `Volatile.Read`.

## System V AMD64 psABI (x86-64 ABI), master at commit e1ce098

- **What:** the LaTeX sources `abi.tex`, `low-level-sys-info.tex` (calling convention, register usage, stack frame, FP control words) and `kernel.tex` (Linux kernel conventions) of the System V Application Binary Interface, AMD64 Architecture Processor Supplement.
- **Version:** commit `e1ce098331da5dbd66e1ffc74162380bcc213236` (2025-03-12) of the `master` branch, the newest content: the repository's tags stop at `abi_0_96` (2005). Retrieved 2026-12-17.
- **Archived:** `research/local/x86-64-psabi-e1ce098/` (not committed: only Intel's changes are licensed (CC-BY-4.0, stated in `abi.tex`); the rest of the document carries no licence, and the title page holds personal e-mail addresses).
- **Origin:** `https://gitlab.com/x86-psABIs/x86-64-ABI/-/tree/e1ce098331da5dbd66e1ffc74162380bcc213236/x86-64-ABI`

**Extract, for M5 task #23 (the x64 voluntary context switch, a function call):**
- Callee-saved ("belong to the calling function"; Figure "Register Usage"): `rbx`, `rbp` (optional frame pointer), `r12`–`r15`, `rsp`, `fs` (thread pointer), the **x87 control word** and the **control bits of MXCSR** ("partial": the status bits are caller-saved). Everything else is caller-saved: `rax`, `rcx`, `rdx`, `rsi`, `rdi`, `r8`–`r11`, APX `r16`–`r31`, **all of `xmm0`–`xmm31`**, `k0`–`k7`, `mm0`–`mm7`, `st0`–`st7`, `tmm0`–`tmm7`, the x87 status word, `tilecfg`. So a switch routine called like a function saves 6 GPRs plus `rsp`, and no vector register; it must preserve MXCSR control bits and the x87 CW only if threads may differ in them.
- Flags: `DF` "must be clear (set to forward direction) on function entry and return"; other user flags are not preserved. The CPU must be in x87 mode on entry (code that used MMX issues `emms`/`femms`).
- Default control words (process start): x87 CW RC = 0 (nearest), PC = 11 (double extended), all six exceptions masked (`0x037F`); MXCSR FZ = 0, RC = 0, all six exceptions masked, DAZ = 0 (`0x1F80`).
- Stack: the end of the argument area is 16-byte aligned (32 or 64 when `__m256`/`__m512` is passed on the stack), so immediately before a `call` `rsp` is a multiple of 16 and on entry `rsp + 8` is. A new thread's first frame must reproduce that: enter a function with `rsp ≡ 8 (mod 16)`, as if called. The 128 bytes below `rsp` are the red zone that leaf functions may use; kernel code must not rely on it (`kernel.tex`: compile with `-mno-red-zone`), because interrupts push onto the same stack.
- `kernel.tex` (informative): kernel code "is not allowed to change the x87 and SSE units" unless it restores them before sleeping or leaving the kernel. dotOS's managed kernel code does use SSE, which is why its trap stubs save FP state (M4).

## RISC-V ELF psABI v2.0-rc1: calling convention and atomics mappings

- **What:** `riscv-cc.adoc` (calling convention) and `riscv-atomic.adoc` (C/C++ atomics to RISC-V mappings) from the RISC-V ELF psABI specification, CC-BY-4.0 (`LICENSE` kept beside them).
- **Version:** tag `v2.0-rc1` (commit `d1085d8b6cbd794c1a2be5dc03df7bfd3eea66db`, 2026-12-03), the latest tag; the last ratified release is `v1.0`. Retrieved 2026-12-17.
- **Archived:** `research/sources/riscv-elf-psabi-v2.0-rc1/`
- **Origin:** `https://github.com/riscv-non-isa/riscv-elf-psabi-doc/tree/v2.0-rc1`

**Extract, for M5 task #23 (the riscv64 voluntary context switch, a function call):**
- Integer registers: callee-saved ("Preserved across calls? Yes") are `sp` (x2), `s0`/`fp` (x8), `s1` (x9), `s2`–`s11` (x18–x27). Not preserved: `ra` (x1), `t0`–`t6` (x5–x7, x28–x31), `a0`–`a7` (x10–x17). `gp` (x3) and `tp` (x4) are "Unallocatable": compiled code never changes them ("procedures should not modify the integer registers tp and gp"), so they are per-thread or per-CPU state the switch sets explicitly, never saves as callee-saved. A platform-specific register "is recommended to use gp", with linker global-pointer relaxation disabled. A frame pointer, if used, is `s0`; the frame record is `{previous fp, ra}` just below the CFA (`ra` at `fp − 8`, previous `fp` at `fp − 16`).
- Floating point (LP64D, `ABI_FLEN` = 64): `fs0`–`fs1` (f8–f9) and `fs2`–`fs11` (f18–f27) are callee-saved; `ft0`–`ft11` and `fa0`–`fa7` are not. Under the base integer convention (LP64) no FP register is preserved. "The Floating-Point Control and Status Register (fcsr) must have thread storage duration": `frm` and `fflags` belong to the thread, so a switch between threads that may differ in `frm` saves `fcsr`.
- Vector: all of `v0`–`v31`, `vl`, `vtype`, `vxrm`, `vxsat` are caller-saved in the standard convention (the vector calling-convention variant makes `v1`–`v7` and `v24`–`v31` callee-saved); `vstart` is zero on entry and return.
- Stack: `sp` 16-byte (128-bit) aligned on procedure entry and kept aligned throughout; memory below `sp` may not be relied on (no red zone). An interrupt handler on the interruptee's stack need not realign if all code follows the standard ABI.

**Extract, for M5 task #27 (what a correct RVWMO lock or atomic looks like):**
- Mappings (Table "Mappings from C/C++ primitives to RISC-V primitives"): load-acquire = `l{b|h|w|d}; fence r,rw`; seq_cst load = `fence rw,rw; l…; fence r,rw`; store-release = `fence rw,w; s…`; seq_cst store = `fence rw,w; s…; fence rw,rw`; fences: acquire `fence r,rw`, release `fence rw,w`, acq_rel `fence.tso`, seq_cst `fence rw,rw`. `l….aq`/`s….rl` forms need Zalasr.
- AMOs: relaxed `amo<op>`, acquire `.aq`, release `.rl`, acq_rel and seq_cst `.aqrl`. LR/SC loops: acquire `lr.aq … sc`, release `lr … sc.rl`, acq_rel `lr.aq … sc.rl`, seq_cst **`lr.aqrl … sc.rl`**. AMOs and LR/SC directly exist only for 32- and 64-bit operands. Compare with RyuJIT's riscv64 `CompareExchange` (the .NET entry above): `lr.aqrl … sc.aq`.
- An LR/SC loop keeps the ISA's eventual-success guarantee only with no floating-point instruction between LR and SC: compute FP read-modify-writes before the LR, then CAS the integer bits.

## Linux v7.3 RISC-V IMSIC driver (IPI identity)

- **What:** `drivers/irqchip/irq-riscv-imsic-state.h` (`GPL-2.0-only`) and `drivers/irqchip/irq-riscv-imsic-early.c` (`GPL-2.0`) from the Linux kernel.
- **Version:** tag `v7.3` (commit `c03c1a14507dfaf8b856c2608f9ac216021fc222`), the same tag as the archived DT bindings. Retrieved 2026-12-17.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/torvalds/linux/tree/v7.3/drivers/irqchip`

**Extract, for M5 IPIs through the IMSIC (task #24):**
- Linux reserves **identity 1** for IPIs (`IMSIC_IPI_ID 1`) and multiplexes 8 logical IPIs over it (`IMSIC_NR_IPI 8`, `ipi_mux_create`); device MSIs use identities from 2 up. Sending is `writel(IMSIC_IPI_ID, <target CPU's interrupt-file VA>)` (Linux's `writel` includes its own I/O write barrier). Each CPU enables identity 1 in its own `eie` when it comes online (`imsic_ipi_starting_cpu`) and disables it when it goes down.
- The handler loops `while ((id = csr_swap(CSR_TOPEI, 0)))`, shifts by `TOPEI_ID_SHIFT` (16), and dispatches identity 1 to the IPI mux before device identities. Kernel parameter `irqchip.riscv_imsic_noipi` turns IMSIC IPIs off (then SBI IPIs are used).

## Linux v7.3 fair scheduler (EEVDF)

- **What:** the Linux scheduler's EEVDF implementation and its supporting files: `kernel/sched/fair.c`, `kernel/sched/sched.h`, `kernel/sched/core.c` (for the nice-to-weight tables) and `kernel/sched/features.h`, each `GPL-2.0` or `GPL-2.0-only`.
- **Version:** tag `v7.3` (commit `c03c1a14507dfaf8b856c2608f9ac216021fc222`), the same tag as the archived DT bindings. Retrieved 2026-12-17.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule). Files: `kernel/sched/fair.c`, `sched.h`, `core.c` and `features.h`.
- **Origin:** `https://github.com/torvalds/linux/tree/v7.3/kernel/sched`

**Extract, for the fair class (task #26, scheduler):**
- **Weights:** `sched_prio_to_weight[40]` (`core.c`), nice −20 … 19: 88761, 71755, 56483, 46273, 36291, 29154, 23254, 18705, 14949, 11916, 9548, 7620, 6100, 4904, 3906, 3121, 2501, 1991, 1586, 1277, **1024 (nice 0)**, 820, 655, 526, 423, 335, 272, 215, 172, 137, 110, 87, 70, 56, 45, 36, 29, 23, 18, 15. Each step is ×1.25 ("10% effect"). `sched_prio_to_wmult[]` holds 2^32 / weight (nice 0: 4194304) to turn divisions into multiplications. On 64-bit, `scale_load(w) = w << 10` and `NICE_0_LOAD = 1 << 20` (`SCHED_FIXEDPOINT_SHIFT` 10, doubled); `scale_load_down(w) = max(2, w >> 10)` for non-zero w. 32-bit uses no extra resolution (`NICE_0_LOAD = 1 << 10`).
- **Virtual time:** each task's `vruntime` advances by `delta_exec × NICE_0_LOAD / weight` (`calc_delta_fair`, called from `update_curr`). The queue's virtual time V is the weight-averaged vruntime, `V = Σ w_i·v_i / Σ w_i` (the zero-lag point). To avoid overflow it is kept relative to `cfs_rq->zero_vruntime` (v0): `sum_w_vruntime = Σ (v_i − v0)·w_i` (s64), `sum_weight = Σ w_i`, updated on every tree insert/remove. `avg_vruntime()` adds the running task (which is not in the tree), divides with a floor for negative sums ("left bias", so `avg_vruntime() + 0` is always eligible), and moves v0 to the result (`sum_w_vruntime -= sum_weight × delta`). With feature `PARANOID_AVG` (off by default) an overflow halves all weights (`sum_shift`, at most 10) and rebuilds the sums.
- **Lag and eligibility:** `lag_i = w_i·(V − v_i)`; the code stores only the virtual lag `vlag = V − v_i`. A task is eligible when lag ≥ 0, tested without division as `Σ (v_j − v0)·w_j ≥ (v_i − v0)·Σ w_j` (`vruntime_eligible`, using a 128-bit product when the architecture has one; on overflow the sign of the key decides).
- **Deadline:** `deadline = vruntime + slice × NICE_0_LOAD / weight` (EEVDF `vd = ve + r/w`). `update_deadline()` runs on each `update_curr`; once `vruntime ≥ deadline` it sets a new deadline from the current vruntime and asks for a reschedule (the request is used up). The slice r is `sysctl_sched_base_slice` = **0.7 ms × (1 + ilog2(min(online CPUs, 8)))** (so 0.7, 1.4, 2.1 or 2.8 ms), unless the task set `sched_attr.sched_runtime`, which is clamped to 0.1 … 100 ms (`custom_slice`). The paper's form `ve(k+1) = vd(k)` is not used: the deadline is recomputed from where vruntime actually is.
- **Pick (`pick_eevdf`):** the per-CPU tree is an rbtree **keyed by deadline**, augmented with `min_vruntime` (minimum vruntime in the subtree), plus `min_slice`/`max_slice` (`RB_DECLARE_CALLBACKS_MULTI(min_vruntime_cb, …)`). Search: if only one task is queued, take it; take the leftmost (earliest deadline) if eligible; otherwise descend: go left whenever the left subtree's `min_vruntime` is eligible, else take the node if eligible, else go right. Finally keep `curr` instead if it is still eligible and its deadline is earlier. With `RUN_TO_PARITY` (default on) the running task is protected until `vprot` (its deadline, or earlier when shorter slices are queued, `PREEMPT_SHORT` on), so it is not preempted every tick. This is the reverse of the paper's tree (the paper keys on eligible time and augments with the minimum deadline).
- **Lag clamp (`entity_lag`):** `vlag = clamp(V − v_i, ±calc_delta_fair(max_slice + TICK_NSEC, se))`, where `max_slice` is the largest slice queued; the comment cites the EEVDF steady-state bound `−r_max < lag < max(r_max, q)`. `update_entity_lag()` stores it on dequeue.
- **Placement on enqueue (`place_entity`, paper strategy 1 with `PLACE_LAG` on):** a returning task keeps its lag, inflated so it survives its own effect on V: `vl_i = vl'_i + w_i·vl'_i / W` (W = queued weight including curr), then `vruntime = V − vl_i`; `deadline = vruntime + vslice`, halved for a newly forked task (`PLACE_DEADLINE_INITIAL`). A task that was not sleeping (migration, reweight) keeps a relative deadline (`PLACE_REL_DEADLINE`). If no other task is queued, lag is dropped and the task starts at V.
- **Delayed dequeue (`DELAY_DEQUEUE`, `DELAY_ZERO` both on):** a task that sleeps while ineligible (negative lag) stays in the tree as "delayed" until it is picked or becomes eligible, so it cannot shed its debt by sleeping; when it is finally removed its lag is clamped to ≤ 0.
- **Reweight (nice change):** `vlag' = vlag × w / w'` and relative deadline scaled the same way; V does not move (proved in the comment of `rescale_entity`). The task is taken out and reinserted around the change.
- **Group scheduling in v7.3 is flattened:** `__enqueue_entity` warns unless the queue is the CPU's root `rq->cfs` and the entity is a task, and `update_curr` advances vruntime only for tasks on `rq->cfs`. Groups no longer have their own EEVDF trees; each task carries a hierarchical weight `h_load.weight`, computed by `__calc_prop_weight` going up the hierarchy: starting from `NICE_0_LOAD`, each level multiplies by the entity's weight and divides by its group runqueue's total weight, and the top level divides by `NICE_0_LOAD`; floor `MIN_SHARES` = 2. Lag, eligibility and deadlines all use `h_load.weight`.
- **Group entity weight (`calc_group_shares`)**, per CPU: `ge.weight = tg.shares × load / tg_weight`, with `load = max(grq.load.weight, grq.avg.load_avg)` and `tg_weight = tg.load_avg − grq.tg_load_avg_contrib + load` (`__calc_smp_shares`), clamped to `[MIN_SHARES, max]`. The static call's initial mode is `calc_concur_shares`, which multiplies `tg_shares` by `min(group's runnable tasks (runnable_avg >> 10, at least 1), group's CPUs)`. The other modes are 0 "up" (`tg.shares` as is), 1 "smp" (the classic formula, whose per-CPU weights sum to about `tg.shares`), 3 "max" (×CPUs, capped at nice −20's weight) and 4 "tasks". `__sched_cgroup_mode_update(mode)` switches between them; its caller is not archived, so whether boot changes the default is unverified. A root group's weight is `ROOT_TASK_GROUP_LOAD = NICE_0_LOAD`. Consequence for dotOS's "two equal-weight groups get equal CPU" test: under Linux's default, a group's total weight grows with its concurrency (up to its CPU count), so two groups with equal `shares` but different numbers of busy threads do **not** get equal CPU on a shared set of CPUs; only the "smp"/"up" formulas give per-group totals equal to `shares`.

## EEVDF technical report (Stoica and Abdel-Wahab, 1995)

- **What:** Ion Stoica, Hussein Abdel-Wahab, "Earliest Eligible Virtual Deadline First: A Flexible and Accurate Mechanism for Proportional Share Resource Allocation", Old Dominion University technical report TR-95-22, revised 26 January 1996, 37 pages.
- **Version:** TR-95-22 (revised 1996-01-26). Retrieved 2026-12-17.
- **Archived:** `research/local/eevdf-stoica-1995/eevdf-tr-95-22.pdf` (not committed: no licence is stated, and it contains personal e-mail addresses)
- **Origin:** `https://people.eecs.berkeley.edu/~istoica/papers/eevdf-tr-95.pdf` (the first author's page; the CiteSeerX copy is byte-identical; the second author's ODU copy answered 403).

**Extract, for the fair class (task #26, scheduler):**
- Model: each client i has weight w_i; in the fluid model it is owed `S_i(t1, t2) = w_i·(V(t2) − V(t1))` (eq. 6), where virtual time `V(t) = ∫ 1/Σ_{j∈A} w_j dτ` (eq. 5) slows as competition grows. Lag `lag_i(t) = S_i − s_i` (owed minus received, eq. 3); Σ lag_i = 0 over active clients.
- Each request of length r gets a virtual eligible time and virtual deadline: `ve(1) = V(t0)` (eq. 9), `vd(k) = ve(k) + r(k)/w_i` (eq. 10), `ve(k+1) = vd(k)` if the whole request was used (eq. 11), otherwise `ve(k+1) = ve(k) + u(k)/w_i` with u the time actually used (eq. 12). **Rule:** give the next quantum to the eligible request (`ve ≤ V`) with the earliest virtual deadline; ties broken arbitrarily.
- Leaving and joining with non-zero lag move V: leave `V = V + lag_j / Σ_{i∈A(t+)} w_i` (eq. 18), join `V = V − lag_j / Σ_{i∈A(t+)} w_i` (eq. 19); a weight change is a leave plus a join at the same instant (eq. 20). With lag 0 V does not jump.
- Three strategies: 1, lag is kept across leave/rejoin (penalise or compensate); 2, lag is dropped on leave (every join has lag 0); 3, a client may leave, join or reweight only at lag 0 (a client with negative lag is held until it reaches 0 by a dummy request of length 0; Linux's delayed dequeue is this). Linux uses strategy 1 with clamping.
- Bounds: in a steady system `−r_max < lag_k < max(r_max, q)` for every client (Theorem 1, tight), where q is the quantum; if no request exceeds a quantum, `−q < lag < q` (Corollary 2), and no proportional-share algorithm can do better (Lemma 5). So a shorter request (slice) means a lower latency bound for that client, independently of its weight.
- Data structure (Appendix B): an augmented binary search tree keyed by ve, each node holding the minimum vd in its subtree; `get_req` finds the eligible request with the earliest deadline in O(log n), as do insert and delete.

## seL4 17.0.0 reference manual and MCS kernel sources

- **What:** the seL4 Reference Manual 17.0.0 (PDF), its LaTeX sources `manual/parts/threads.tex` and `objects.tex`, and the MCS kernel files `src/kernel/sporadic.c`, `include/kernel/sporadic.h`, `src/object/schedcontext.c`, `include/object/schedcontext.h`, `src/object/schedcontrol.c` and `include/object/structures.h`. All are `GPL-2.0-only` (the manual says "You may use this manual and its sources under the terms of the GPL license, version 2"); `LICENSES/GPL-2.0-only.txt` and the repository's `LICENSE.md` (CC-BY-SA-4.0, whose text is also kept) are beside them.
- **Version:** release `17.0.0` (2026-10-30; tag object `ab504cd4`, commit `62e345c240a15671484530b4e6e069ce266c28d7`). Retrieved 2026-12-17.
- **Archived:** `research/sources/sel4-17.0.0/` holds the manual (`seL4-manual-17.0.0.pdf`, `manual_parts_threads.tex`, `manual_parts_objects.tex`) and its licences. The kernel sources are **linked, not archived**, at the pinned origin below.
- **Origin:** `https://github.com/seL4/seL4/releases/tag/17.0.0` (asset `seL4-manual-17.0.0.pdf`) and `https://github.com/seL4/seL4/tree/17.0.0`.

**Extract, for the per-thread budget/period real-time class (task #26, scheduler):**
- **Parameters:** a scheduling context (SC) holds budget b and period p, both given in microseconds and stored in timer ticks. Validation in `SchedControl_ConfigureFlags`: budget and period each ≤ `MAX_PERIOD_US` and ≥ `MIN_BUDGET`, and budget ≤ period, else a range error. `MIN_BUDGET = 2 × kernel WCET × CONFIG_KERNEL_WCET_SCALE`: every queued thread must have enough budget to enter and leave the kernel once. `MAX_PERIOD_US` defaults to `getMaxUsToTicks() / 8`, so `5 × MAX_PERIOD` never overflows a 64-bit time (`MAX_RELEASE_TIME = UINT64_MAX − 5 × MAX_PERIOD_TICKS`). The kernel enforces b/p as an upper bound only; it does **no admission test**, and a thread runs only if it is the highest-priority runnable thread (priority stays a thread attribute, 0–255).
- **b == p means round-robin:** the kernel stores period 0 and two refills that are always ready; the budget acts as a time slice, and at exhaustion the thread is refilled immediately and moved to the tail of its priority queue.
- **b < p uses sporadic servers** (Stanovic et al., "Defects of the POSIX sporadic server"): the SC holds a circular queue of refills `{ rTime, rAmount }` (absolute ready time, amount), at least `MIN_REFILLS` = 2, at most what fits in the object (`(2^sizeBits − sizeof(sched_context_t)) / sizeof(refill_t)`), further limited per SC by `extra_refills` + 2. Invariant: the amounts always sum to the budget, and refills are ordered with `rTime + rAmount ≤ next.rTime`.
- **Charging (`refill_budget_check(usage)`):** while the head refill is fully used, move it whole to `rTime + period` (`schedule_used`); charge the remainder from the head and schedule a refill `{ head.rTime + period, usage }`; move the head's `rTime` forward by `usage`. `schedule_used` merges a new refill into the tail when they overlap; if the queue is full it delays the tail (`tail.rTime = new.rTime − tail.rAmount`) and merges. If the head is then below `MIN_BUDGET`, merge it into the next refill and move that one earlier by the merged amount. So no window of length p ever sees more than b consumed ("sliding window").
- **Unblock (`refill_unblock_check`):** when a sporadic thread wakes and its head refill is ready, set `head.rTime = now` and merge every following refill whose `rTime` is now within the head's span. A thread whose head refill is not ready goes into the **release queue** (ordered by the time of its next refill), not the ready queue.
- **Reconfiguring a running SC (`refill_update`):** truncate to the head refill; if it is ready, set its time to now; if its amount ≥ the new budget, trim it; otherwise add the rest as a refill one new period later. This keeps the old bandwidth limit across the change. An inactive SC simply restarts with `refill_new` (full budget ready now).
- **Flag `seL4_SchedContext_Sporadic`:** delay refills from when the thread becomes runnable (sporadic server only); without it, constant bandwidth (the sliding window is applied when the thread becomes current).
- **Timing (from the 2018 paper, below):** the kernel is tickless. On each switch it sets the timer to the earlier of the current SC's budget expiry and the head of the release queue. Time is charged only when the SC changes, so the timer is reprogrammed only then; if a kernel entry finds less than `MIN_BUDGET` left, the kernel behaves as if the timer had fired.
- **Timeout faults:** raised when a thread has used up its budget and has a timeout handler endpoint (`TCB_SetTimeoutEndpoint`); otherwise the thread just waits for its refill. The message carries the SC's badge and the microseconds consumed since the last fault (`seL4_TimeoutFault_Data`, `…_Consumed`). Handlers may give an emergency budget, raise the budget, suspend the thread or roll back a server.
- **Passive servers and donation:** a thread without an SC is passive and cannot run until it receives one. `seL4_Call` to a passive server lends the caller's SC through a reply object; the reply returns it. Notifications can carry an SC for passive interrupt handlers. SC fields (`structures.h`): `scPeriod`, `scConsumed`, `scCore` (the CPU the SC gives time on; threads migrate with their SC), `scTcb`, `scReply`, `scNotification`, `scBadge`, `scYieldFrom`, `scRefillMax`, `scRefillHead`, `scRefillTail`, `scSporadic`; then the refill array.

## Scheduling-context capabilities (Lyons, McLeod, Almatary, Heiser, EuroSys 2018)

- **What:** Anna Lyons, Kent McLeod, Hesham Almatary, Gernot Heiser, "Scheduling-Context Capabilities: A Principled, Light-Weight Operating-System Mechanism for Managing Time", EuroSys '18, doi 10.1145/3190508.3190539. Authors' copy.
- **Version:** EuroSys 2018 camera-ready. Retrieved 2026-12-17.
- **Archived:** `research/local/sel4-sc-caps-lyons-2018/Lyons_MAH_18.pdf` (not committed: ACM copyright, which reserves redistribution, and it contains personal e-mail addresses)
- **Origin:** `https://trustworthy.systems/publications/full_text/Lyons_MAH_18.pdf` (the ACM Digital Library PDF answered 403).

**Extract, for the per-thread budget/period real-time class (task #26, scheduler):**
- An SC is a period T and budget C ≤ T, bounding utilisation at U = C/T. It generalises a time slice; priority stays a separate thread attribute. Setting budgets is admission control and needs the per-core `sched_control` capability.
- Sporadic servers keep the sliding-window property: in any interval no longer than T, at most C is consumed, so a thread cannot save budget and then run for more than C at once. When a thread is preempted at time t, its used budget is replenished at t + T. The number of replenishments is bounded per SC; with a bound of one it degrades to a polling server (unused budget is lost until the next period). More refills mean less lost budget but more fragmentation and overhead.
- A thread whose budget runs out while a refill is ready stays runnable and goes to the tail of its priority's ready queue (round-robin within a priority); otherwise it waits in the release queue.
- Invariant: any thread in a scheduling or endpoint queue has enough budget to exit the kernel, so scheduler precision is 2 × the kernel's WCET. This removes timeout-fault checks from many wake-up paths.

## RISC-V unprivileged ISA: RVWMO, the A extension, Zihintpause and Zawrs

- **What:** chapters of the RISC-V unprivileged ISA manual, CC-BY-4.0 (`LICENSE` kept beside them): `rvwmo.adoc` (the RVWMO memory model), `mm-explanatory.adoc` (its explanatory appendix with the porting and C/C++ mapping tables), `a-st-ext.adoc`, `zalrsc.adoc` and `zaamo.adoc` (the A extension, LR/SC and AMOs), `zihintpause.adoc` (`pause`), `zawrs.adoc` (wait-on-reservation-set), `rv32.adoc` (the RV32I base chapter, for FENCE and FENCE.TSO), `zifencei.adoc` (`fence.i`, retrieved 2026-12-22), `rv-32-64g.adoc` (the opcode listing) and the encoding figures `mem-order.edn`, `atomic-mem.edn`, `load-reserve-st-conditional.edn`.
- **Version:** `riscv/riscv-isa-manual` release `riscv-isa-release-25d24b1-2026-12-15` (commit `25d24b1fc683597bc58e384b61510392e8712a3d`), the same release as the archived privileged chapter. Retrieved 2026-12-17.
- **Archived:** `research/sources/riscv-unprivileged-25d24b1/`
- **Origin:** `https://github.com/riscv/riscv-isa-manual/tree/riscv-isa-release-25d24b1-2026-12-15/src/unpriv` (the `.edn` figures from `src/unpriv/images/wavedrom/`). `modules/unpriv/pages/` holds only links to these files.

**Extract, for running written code on riscv64 (#116, `zifencei.adoc`):**
- Stores to instruction memory are not guaranteed visible to a hart's instruction fetches until that hart executes `fence.i`, which then covers every store already visible to it. It does nothing for other harts: the writer must execute a data `fence`, then have every remote hart execute `fence.i`.

**Extract, for spinlocks, atomics and barriers on riscv64 (#27 locks):**
- **FENCE** (`rv32.adoc`, `mem-order.edn`): opcode `0001111` (MISC-MEM), funct3 `000`, rd and rs1 must be written as 0 (reserved; base implementations ignore them). Bits: SW 20, SR 21, SO 22, SI 23 (successor set, bits 23:20 = I O R W), PW 24, PR 25, PO 26, PI 27 (predecessor, bits 27:24), fm 31:28. fm `0000` = normal fence; fm `1000` with pred = succ = RW is FENCE.TSO; every other fm and reserved pred/succ combination must execute as a normal fence. Derived encodings: `fence rw,rw` `0x0330000F`, `fence r,rw` `0x0230000F`, `fence rw,w` `0x0310000F`, `fence r,r` `0x0220000F`, `fence w,w` `0x0110000F`, `fence iorw,iorw` `0x0FF0000F`, `fence.tso` `0x8330000F`, `pause` `0x0100000F`.
- FENCE.TSO orders earlier loads before all later memory operations and earlier stores before later stores; it leaves an earlier non-AMO store unordered with a later non-AMO load. Treating it as `fence rw,rw` is always correct, and it is not optional: hardware without TSO optimisation runs it as a full fence.
- Fences order memory R/W separately from device I/O (I/O bits); ordering a main-memory write before an MMIO write needs `fence w,o` or stronger. Fences and aq/rl annotations are **not cumulative**, but RVWMO is multi-copy atomic, so fence bits can be reasoned about per hart.
- **AMO / LR / SC encoding** (`atomic-mem.edn`, `load-reserve-st-conditional.edn`, `rv-32-64g.adoc`): R-type, opcode `0101111` (AMO), rd 11:7, funct3 14:12 (`010` word, `011` doubleword, RV64 only), rs1 19:15 (address), rs2 24:20 (source; 0 for LR), **rl = bit 25, aq = bit 26**, funct5 31:27. funct5: LR `00010`, SC `00011`, AMOSWAP `00001`, AMOADD `00000`, AMOXOR `00100`, AMOAND `01100`, AMOOR `01000`, AMOMIN `10000`, AMOMAX `10100`, AMOMINU `11000`, AMOMAXU `11100`. (The `atomic-mem.edn` figure labels funct5 with `bits: 6`, which totals 33 bits; the opcode table fixes funct5 at bits 31:27.)
- **aq/rl semantics** (`rvwmo.adoc`, `zaamo.adoc`): an AMO or LR with aq set carries an acquire-RCsc annotation; an AMO or SC with rl set carries release-RCsc; both bits give both. aq: no later memory operation of this hart is observed before the AMO. rl: the AMO is not observed before earlier memory accesses of this hart. aq+rl: sequentially consistent, cannot be reordered with earlier or later operations of the hart. These orderings apply only within the AMO's address domain (memory or I/O). PPO rules 5–7: an acquire orders everything after it; a release orders everything before it; two RCsc-annotated operations are ordered with each other (this is what gives store-release → load-acquire ordering).
- **`sc.aq` and `lr.rl` are not useful** (`zalrsc.adoc`): "Software should not set the _rl_ bit on an LR instruction unless the _aq_ bit is also set, nor should software set the _aq_ bit on an SC instruction unless the _rl_ bit is also set. LR.rl and SC.aq instructions are not guaranteed to provide any stronger ordering than those with both bits clear, but may result in lower performance." So an SC with only bit 26 (aq) set is, for ordering purposes, a plain SC.
- An LR/SC pair gets acquire from `lr.aq` and release from `sc.rl`; `lr.aq` + `sc.rl` is seq_cst in the C++ sense, but "does not act as a fence for ordering ordinary load and store instructions before and after the sequence". PPO rule 8: an SC is ordered after its paired LR even without a data dependency.
- **Acquire/release with fences** (`mm-explanatory.adoc`): acquire = `fence r,rw` after the load (orders all earlier loads, coarser than `.aq`); release = `fence rw,w` before the store. The appendix's spinlock example: acquire `again: amoswap.w.aq t0, t0, (a0); bnez t0, again`, release `amoswap.w.rl x0, x0, (a0)`; or the same with plain `amoswap.w` followed by `fence r,rw` and preceded by `fence rw,w`.
- **C/C++ mappings** (table `c11mappings`, the current recommended mapping): load relaxed `l{b|h|w|d}`; load acquire `l; fence r,rw`; load seq_cst `fence rw,rw; l; fence r,rw`; store relaxed `s`; store release `fence rw,w; s`; store seq_cst `fence rw,w; s`; thread_fence acquire `fence r,rw`, release `fence rw,w`, acq_rel `fence.tso`, seq_cst `fence rw,rw`. RMW: relaxed `amo<op>`, acquire `.aq`, release `.rl`, acq_rel and seq_cst `.aqrl`. LR/SC: acquire `lr.aq … sc`, release `lr … sc.rl`, acq_rel `lr.aq … sc.rl`, seq_cst `lr.aqrl … sc.rl`. Note: an acquire load needs the `fence r,rw` **after** the load; a sequence that puts a fence only before a load (`fence rw,rw; ld`) does not give that load acquire ordering with respect to later accesses.
- **Linux mappings** (table `linuxmappings`): `smp_mb` `fence rw,rw`, `smp_rmb` `fence r,r`, `smp_wmb` `fence w,w`, `mb` `fence iorw,iorw`, `rmb` `fence ri,ri`, `wmb` `fence wo,wo`, `smp_load_acquire` `l; fence r,rw`, `smp_store_release` `fence.tso; s`; fully ordered atomic `amo<op>.aqrl` or `lr.aq; <op>; sc.aqrl; bnez`. The release mappings are deliberately stronger (`fence.tso`, `sc.aqrl`) so that accesses in one critical section stay ordered before those in the next critical section on the same hart, whichever acquire mapping is used. TSO (x86) mapping: load `l; fence r,rw`, store `fence rw,w; s`, LOCK RMW `amo.aqrl`, `mfence` `fence rw,rw`. Arm mapping: `dmb` `fence rw,rw`, `dmb ld` `fence r,rw`, `dmb st` `fence w,w`, `ldar` `fence rw,rw; l; fence r,rw`, `stlr` `fence rw,w; s`, `ldaxr` `lr.aqrl`, `stlxr` `sc.rl`.
- **LR/SC rules** (`zalrsc.adoc`): LR/SC/AMO addresses must be naturally aligned, else address-misaligned or access-fault exception. SC writes 0 to rd on success, non-zero on failure (1 = unspecified failure; portable code tests only non-zero). Any SC, successful or not, invalidates the hart's reservation; a hart holds one reservation; an SC pairs only with the most recent LR. An SC must fail if another hart's store to the reservation set, or a device write to the LR's bytes, is observed between LR and SC, or if another SC (any address) lies between them.
- **Constrained LR/SC loop** (the only kind with guaranteed eventual success): at most 16 instructions placed sequentially in memory; between LR and SC only base I (or E) instructions, plus their C/Zcb compressed forms, excluding loads, stores, backward jumps, taken backward branches, JALR, FENCE and SYSTEM; the retry code may branch backwards but is otherwise under the same rule; SC to the same effective address and size as the latest LR; memory must have the LR/SC eventuality property (an execution-environment fact). Guarantee is livelock-freedom only: some hart eventually exits, unless others keep storing to the reservation set. Unconstrained sequences may fail forever; `pause` inside the sequence voids the guarantee. Implementations may make the reservation set arbitrarily large.
- **Context switch** (`zalrsc.adoc` note): a preemptive context switch should execute an SC to a scratch word to invalidate any outstanding reservation (also when remapping pages that might hold a live reservation). This applies to the #23 switch path too.
- **Progress axiom**: no memory operation is preceded in global memory order by an infinite sequence of others, so a store that releases a spinlock eventually becomes visible to a spinning hart. No fairness beyond that.
- **Zihintpause**: `pause` = FENCE with pred = W, succ = 0, fm = 0, rd = rs1 = x0 (`0x0100000F`). A HINT: it executes on every RV64I hart (as a no-op fence with an empty successor set) whether or not Zihintpause is implemented, and imposes no ordering. Its delay is bounded and may be zero, roughly a cache-miss latency; use one `pause` per spin-loop iteration before re-reading the lock.
- **Zawrs** (an option, probe the DT ISA string for `zawrs`): `wrs.nto` `0x00D00073`, `wrs.sto` `0x01D00073` (SYSTEM, funct12 `0x00D` / `0x01D`, other fields 0). After an LR registers a reservation set, WRS stalls until the set is written, a locally enabled interrupt is pending (regardless of the global enables), or (STO) a short timeout; it may wake for any reason, so callers loop. With `mstatus`.TW = 1, `wrs.nto` that does not complete in a bounded time raises illegal instruction outside M-mode. This is the riscv64 analogue of Arm's LDAXR + WFE wait.

## Arm Architecture Reference Manual for A-profile (DDI 0487, issue N.a)

- **What:** Arm Architecture Reference Manual for A-profile architecture, ARM DDI 0487 issue N.a (EAC, non-confidential, 17 597 pages, published 2026-12-15). Used sections: B2.3 (formal ordering definitions), B2.6 (memory barriers), B2.12 (synchronization and semaphores), C5.5 (TLBI system instructions), C6.2 (DMB, DSB, ISB, CLREX, LDAR, LDAXR, STLR, STLXR, SEV, SEVL, WFE, YIELD, CAS), D1.7 (low-power states, the Event Register), D8.16–D8.17 (break-before-make, TLB maintenance), D12.2 (event streams), K11 (barrier litmus tests).
- **Version:** N.a. Retrieved 2026-12-17.
- **Archived:** `research/local/arm-arm-ddi0487-na/DDI0487N_a_a-profile_architecture_reference_manual.pdf` (not committed: the licence does not permit redistribution). Page numbers below are the manual's printed labels (for example B2-345). The manual numbers its pages globally, so the number after the hyphen is the PDF page index: `pdftotext -f 345 -l 355` extracts B2-345 to B2-355.
- **Origin:** `https://developer.arm.com/documentation/ddi0487/latest` (metadata from `https://documentation-service.arm.com/documentation/ddi0487/latest`; PDF from `https://documentation-service.arm.com/static/6b217f8a710e1b466d902eb8`).

**Extract, for spinlocks, barriers, WFE waiting and TLB shootdown on arm64 (#27 locks; the TLBI facts also serve #24):**
- **Exclusives** (B2.12, B2-345 to B2-355): LDXR/STXR, LDAXR (acquire)/STLXR (release), byte (`B`), halfword (`H`), register and pair (`P`) forms, plus CLREX. A Load-Exclusive marks the PA in the local monitor and, for shareable memory, the global monitor; Store-Exclusive writes status 0 on success, 1 on failure, into `Ws`. "A Store-Release Exclusive instruction has the release semantics only if the store is successful." One outstanding exclusive per PE; reservation granule IMPLEMENTATION DEFINED, 4–512 words (CTR_EL0.ERG, else assume 512 words = 2 KiB; separate exclusively accessed objects by the granule for performance).
- A global monitor is architecturally guaranteed only for Inner or Outer Shareable, Inner and Outer Write-Back Normal memory. Elsewhere (Device, Non-cacheable) exclusives may abort, fault (DFSC `0b110101`), act as NOP or leave the result UNKNOWN: locks must live in normal write-back memory. With the MMU off there is no architectural guarantee at all (the manual points to Lamport's bakery algorithm).
- **Forward progress without FEAT_LSE** (B2-353): a LoadExcl/StoreExcl loop is guaranteed to progress only if, between the Load-Exclusive and the Store-Exclusive, there are no explicit memory accesses, prefetches, system register writes, address translation, cache or TLB maintenance, exception-generating instructions or returns, ISB, WFE/WFI, YIELD, CLREX, indirect branches or BL; and between a failing Store-Exclusive and the retried Load-Exclusive no store/PRFM to the granule, no other Store-Exclusive, and all accesses within one 512-byte block. Same VA, same size, same register count and same memory attributes for the pair, or the result is CONSTRAINED UNPREDICTABLE. Arm recommends at most 128 bytes between the two instructions. With FEAT_LSE the same rules are only recommendations.
- **Context switch** (B2.12.4): an exception return clears the local monitor, so a context switch normally needs no CLREX. After a Data Abort the monitor state is UNKNOWN.
- **Clear-global-monitor event** (B2.12.2.1.1, B2-350): whenever the global monitor for a PE goes from Exclusive to Open, an event is generated and held in that PE's Event Register. B2.12.6: this "is equivalent to issuing an SEVL instruction on the PE for which the monitor state has changed. It removes the need for spinlock code to include an SEV instruction after clearing a spinlock."
- **Event Register** (D1.7.1, D1-7432): one bit per PE, not directly accessible, reset UNKNOWN. Set by SEV on any PE, SEVL on this PE, an exception return, the clearing of this PE's global monitor, a Generic Timer event stream event, or an IMPLEMENTATION DEFINED event. Cleared only by WFE/WFET. WFE with the register set clears it and completes at once; with it clear the PE may sleep until a WFE wakeup event: SEV from any PE, an unmasked physical IRQ/FIQ/SError (and some masked ones per the masking tables), the event stream, global-monitor clearing, debug, or WFET timeout. WFE may also be a NOP or wake for any reason; software must tolerate spurious wakeups.
- **SEV** (D1-7434): the ordering of the event against earlier memory accesses is not guaranteed; Arm recommends a DSB before any SEV. Do not rely on low-latency SEV wakeup; the preferred pattern is SEVL plus LDAXR. SEVL is ordered before a later WFE on the same PE without barriers.
- **WFE lock patterns** (K11.3, K11-17449 to K11-17453, informative): simple lock acquire `SEVL; PRFM PSTL1KEEP,[X1]; Loop: WFE; LDAXR W5,[X1]; CBNZ W5,Loop; STXR W5,W0,[X1]; CBNZ W5,Loop`; release `STLR WZR,[X1]`. **Ticket lock** (lower halfword = current ticket, upper = next ticket, little-endian, one 32-bit word): take a ticket with `Loop1: LDAXR W5,[X1]; ADD W3,W5,#0x10000; STXR W6,W3,[X1]; CBNZ W6,Loop1`; if `(W5 & 0xFFFF) != W5 >> 16` then `SEVL; Loop2: WFE; LDAXRH W6,[X1]; CMP W6, W5, LSR #16; B.NE Loop2` (the LDAXRH arms the monitor so the owner's release store wakes the waiter); release `ADD W6,W6,#1; STLRH W6,[X1]`. Without WFE, the spin is `LDARH`. Lock acquire needs acquire semantics (LDAXR); release needs release semantics (STLR), no exclusive.
- **Load-Acquire / Store-Release** (B2.6.10, B2-316/317): LDAR/LDAXR order the load before all later accesses; STLR/STLXR order all earlier accesses (including those from other PEs already observed) before the store; a Load-Acquire after a Store-Release in program order is ordered after it (RCsc), but not a Load-AcquirePC (LDAPR, FEAT_LRCPC). They "can remove the requirement to use the explicit DMB instruction."
- **DMB** (C6.2.150): `0xD50330BF | CRm << 8`. In issue N.a the shareability variants are deprecated aliases: CRm `1001` ISHLD "has the same behavior as LD", `1010` ISHST = ST, `1011` ISH = SY, likewise OSH*/NSH*; `1101` LD (earlier reads before later reads and writes), `1110` ST (writes before writes), `1111` SY (all). DMB orders but does not complete accesses.
- **DSB** (C6.2.152, B2.6.9): `0xD503309F | CRm << 8` (CRm `0000` is SSBB, `0100` PSSBB). ISHLD/ISHST/OSHLD/OSHST/NSHLD/NSHST are deprecated aliases of LD/ST, but ISH (`1011`), NSH (`0111`), OSH (`0011`) and SY (`1111`, Outer Shareable) still set the maintenance scope for TLBI and IC completion: DSB NSH completes local TLBI/IC, **DSB ISH completes TLBI/IC broadcast to the Inner Shareable domain**, DSB OSH the Outer Shareable domain. Only a full DSB (neither LD nor ST) waits for TLBI and cache maintenance. No later instruction may change state until the DSB completes.
- **ISB** `0xD5033FDF`: context synchronization; not broadcast, so each PE that must see a change runs its own ISB.
- **Hint and other encodings** (C6.2, HINT space `0xD503201F | CRm:op2 << 5`): YIELD `0xD503203F`, WFE `0xD503205F`, WFI `0xD503207F`, SEV `0xD503209F`, SEVL `0xD50320BF`; CLREX `0xD5033F5F` (CRm ignored). YIELD is a NOP hint for spin loops on SMT/SMP (B1.5.3).
- **FEAT_LSE atomics** (CAS/CASA/CASAL/CASL, LD<op>, SWP): optional in Armv8.0, mandatory from Armv8.1; detect with ID_AA64ISAR0_EL1.Atomic bits 23:20 = `0b0010` (`0b0011` adds 128-bit forms). The test CPU `cortex-a72` is Armv8.0 without LSE, so kernel atomics must use LDAXR/STLXR loops there. An LSE atomic whose destination is WZR/XZR (e.g. the ST<op> aliases) has no acquire semantics.
- **Event stream** (D12.2, with the archived CNTKCTL_EL1 page): CNTKCTL_EL1.EVNTEN bit 2 enables an event from CNTVCT_EL0, EVNTDIR bit 3 picks the edge, EVNTI bits 7:4 the counter bit (8–23 if FEAT_ECV and EVNTIS). Arm suggests it to bound a WFE polling loop.
- **TLBI** (C5.5, D8.17): `TLBI <op>{, Xt}` is `SYS #op1, C8, Cm, #op2, Xt`, encoding `0xD5080000 | op1 << 16 | CRn << 12 | CRm << 8 | op2 << 5 | Rt`. EL1, Inner Shareable: VMALLE1IS (op1 0, CRm 3, op2 0, no register: `0xD508831F`), VAE1IS (CRm 3, op2 1: `0xD5088320 | Rt`), ASIDE1IS (CRm 3, op2 2), VAAE1IS (CRm 3, op2 3), VALE1IS (CRm 3, op2 5: last level only). Local (non-broadcast) forms use CRm 7 (VAE1 op2 1, VALE1 op2 5). Register operand: ASID bits 63:48 (upper 8 bits 0 for 8-bit ASIDs), TTL hint bits 47:44 (RES0 without FEAT_TTL; `00xx` = no hint; a wrong TTL means nothing need be invalidated), VA[55:12] in bits 43:0. VAE1IS invalidates matching non-global entries with the ASID plus global entries for the VA, and walk-cache entries above the leaf that match the ASID; VALE1IS only final-level entries. Under VHE (HCR_EL2.{E2H,TGE} = {1,1}) the E1 forms executed at EL2 act on the EL2&0 regime. UNDEFINED at EL0.
- **TLBI completion** (D8-8063 to D8-8065): TLBI effects can be observed in any order relative to loads, stores, other TLBIs and cache maintenance unless a DSB separates them. A TLBI by PEx is guaranteed finished on other PEs only after PEx executes a DSB (of the right scope); "the execution of a DSB by a different observer does not have this effect" (K11-17463). On the issuing PE, completion needs DSB then a context synchronization event (ISB); with FEAT_ETS2, a DSB alone suffices for non-executable translations. When complete, no observer performs new accesses through the old translation, and the TLBI waits for in-flight accesses using it.
- **Broadcast invalidation sequence** (K11.5.3.2, informative): `STR X11,[X1]` (update the descriptor); `DSB ISH` ("ensures visibility of the update to translation table walks"); `TLBI VAE1IS, X10`; `DSB ISH` (completion on all PEs); `ISB` (local only; other PEs run their own ISB if they need context synchronization). **Break-before-make** (D8-8048, required when changing memory type, shareability, cacheability, a writable OA, block size, or creating an overlapping global entry): write an invalid entry; DSB; broadcast TLBI; DSB; write the new entry; DSB (then ISB). K11.5.3.4 adds `IC IALLUIS` only when executable memory moved.
- **`DSB ISHST` before TLBI: not stated in prose, unconfirmed.** The manual's own sequences use `DSB ISH`. The formal model (B2.3, DSB-ordered-before, B2-284) has a DSB ST clause: an Explicit Memory Write before a DSB ST is DSB-ordered-before any later Effect that is neither an Implicit TTD Memory Effect nor an instruction-fetch read, which includes a later TLBI Effect; only with FEAT_ETS2 does it also cover later translation table walks. That is consistent with Linux's `dsb ishst; tlbi …is; dsb ish; isb`, but the derivation is ours, not a sentence in the manual. And since ISHST is now an alias of ST, `DSB ISHST` = `DSB ST`.

## AMD64 Architecture Programmer's Manual, Volume 3, revision 3.39

- **What:** AMD64 Architecture Programmer's Manual Volume 3: General-Purpose and System Instructions, publication 24594, revision 3.39 (October 2026), "AMD Public Use". Appendix E, "Obtaining Processor Information Via the CPUID Instruction".
- **Version:** 3.39. Retrieved 2026-12-17.
- **Archived:** `research/local/amd-apm-vol3-24594-3.39/24594_3.39_APM_Vol3.pdf` (not committed: the licence does not permit redistribution; its notice prohibits "unauthorized copying … distribution")
- **Origin:** `https://docs.amd.com/v/u/en-US/24594_3.39_APM_Vol3` (PDF from `https://docs.amd.com/api/khub/documents/BqEoC2FadIAgbrUdEzDJIg/content`). The old `https://www.amd.com/…/24594.pdf` URL answers 404.

**Extract, for M5 CPU topology on x64 with an AMD vendor string (task #25; QEMU's TCG `-cpu max` reports `AuthenticAMD`, see the QEMU entry):**
- **Leaves 2h–4h are reserved on AMD.** Cache topology comes from 8000_001Dh, not leaf 4.
- **Fn8000_0001_ECX:** bit 1 CmpLegacy, bit 22 TopologyExtensions. When TopologyExtensions = 0, Fn8000_001Dh and Fn8000_001Eh are **reserved** and must not be read.
- **Fn0000_0001_EBX:** [31:24] LocalApicId; [23:16] LogicalProcessorCount = logical processors per package when EDX[28] HTT = 1 and CmpLegacy = 1 (legacy, deprecated).
- **Fn8000_0008_ECX:** [7:0] NC = threads in the package − 1; [15:12] ApicIdSize = APIC-ID bits that identify a thread within the package; MNLP = 2^ApicIdSize, or NC + 1 when ApicIdSize = 0; [17:16] PerfTscSize. AMD calls the ApicIdSize method "Extended Method (Recommended)" (§E.5.2).
- **Fn0000_000B on AMD** (§E.3.8): sub-leaf 0 thread level (EAX[4:0] ThreadMaskWidth, EBX[15:0] logical processors per core, ECX[15:8] = 1), sub-leaf 1 core level (EAX[4:0] CoreMaskWidth, EBX[15:0] logical cores in the socket, ECX[15:8] = 2); EDX = 32-bit x2APIC ID; an unimplemented level returns EAX = 0. Same encoding as Intel's.
- **Fn8000_001D** (cache n in ECX, until EAX[4:0] = 0): EAX[4:0] type (1 data, 2 instruction, 3 unified), [7:5] level, bit 8 self-initialising, bit 9 fully associative, [25:14] NumSharingCache = sharers − 1. ShareId = LocalApicId >> log2(NumSharingCache + 1), rounding NumSharingCache + 1 up to a power of two; equal ShareId = same cache. EBX [31:22] ways − 1, [21:12] partitions − 1, [11:0] line − 1; ECX sets − 1; EDX bit 0 WBINVD scope, bit 1 inclusive.
- **Fn8000_001E:** EAX ExtendedApicId (32 bits); EBX [15:8] ThreadsPerComputeUnit − 1 and [7:0] ComputeUnitId (CPUs sharing a compute unit: ShareId = LocalApicId >> log2(ThreadsPerComputeUnit + 1)); ECX [10:8] NodesPerProcessor − 1 (node = die), [7:0] NodeId (unique system-wide); EDX reserved.
- **Fn8000_0026** (extended CPU topology, heterogeneous-capable; ECX = level from 0 until ECX[15:8] = 0): EAX bit 31 AsymmetricTopology, bit 30 HeterogeneousCores, bit 29 EfficiencyRankingAvailable (core level only), [4:0] MaskWidth (shift of the extended APIC ID for a unique ID at this level); EBX [31:28] CoreType, [27:24] NativeModelID, [23:16] PwrEfficiencyRanking (lower = less power and less performance; core level only), [15:0] NumLogProc at this level; ECX [15:8] LevelType 1 core, 2 complex, 3 die, 4 socket, [7:0] input ECX; EDX extended APIC ID. EAX[31:29] = 0 at a level means every component there is symmetric and homogeneous.

## Devicetree schema (dt-schema) v2026.12: CPU map, CPUs and NUMA

- **What:** the core DT schemas that replaced Linux's `cpu-topology.txt` and `numa.txt`: `cpu-map.yaml`, `cpus.yaml`, `cpu.yaml`, `numa-distance-map-v1.yaml` (`GPL-2.0 OR BSD-2-clause`) and `memory.yaml` (`BSD-2-Clause`), from the `devicetree-org/dt-schema` project.
- **Version:** tag `v2026.12` (commit `6eb27129c85d2b2238c4162fd332e634e411e164`). Retrieved 2026-12-17.
- **Linked, not archived:** other projects' source code is read at the pinned origin below, not copied into the repository (`.agents/skills/research-provenance/SKILL.md`, local rule).
- **Origin:** `https://github.com/devicetree-org/dt-schema/tree/v2026.12/dtschema/schemas`

**Extract, for M5 CPU and NUMA topology from a device tree (task #25):**
- `/cpus/cpu-map` is a direct child of `/cpus`. Its children are `socketN` or `clusterN` nodes (N from 0, unique and sequential among siblings); a socket or cluster holds either only `clusterN` children (clusters may nest) or only `coreN` children; a `coreN` holds either `threadN` children or a `cpu` phandle; a `threadN` holds a `cpu` phandle. The leaf level is `thread` when the CPUs have SMT, else `core`, and every core/thread in the system must appear. Any other shape "is invalid and therefore must be ignored". The association of sockets with NUMA nodes is outside this binding.
- `/cpus`: `#address-cells` ≥ 1, `#size-cells` = 0; `cpu@<unit>` children. `cpu.yaml` allows `numa-node-id` on a `cpu` node.
- `memory.yaml`: `/memory@<addr>` nodes with `device_type = "memory"`, `reg` (up to 1024 entries) and optional `numa-node-id` (u32, the node's unique token).
- `/distance-map` (only one, in the root): `compatible = "numa-distance-map-v1"`, `distance-matrix` = list of `<from to distance>` u32 triples, distance ≥ 10, self = 10, others > 10, entries in ascending lexicographic order. "The distances are equal in either direction." Without the node a default matrix is used (the schema does not give it).

## Virtual I/O Device (VIRTIO) Version 1.2, Committee Specification 01

- **What:** OASIS "Virtual I/O Device (VIRTIO) Version 1.2", CS01, 1 July 2022. Its notices permit copying and distribution with the copyright notice and that section kept.
- **Version:** 1.2 CS01. Retrieved 2026-12-22.
- **Archived:** `research/sources/virtio-v1.2-cs01/virtio-v1.2-cs01.html.gz` (the HTML edition, compressed, unchanged)
- **Origin:** `https://docs.oasis-open.org/virtio/virtio/v1.2/cs01/virtio-v1.2-cs01.html`

**Extract, for the modern virtio-pci transport, the split virtqueue, virtio-console and the simulated virtio-blk (#61).** Structures are little-endian. The spec gives C structures, so offsets are derived from field order.
- **Identity (4.1.2):** vendor `0x1AF4`; modern device id `0x1040` + virtio id (block 2: `0x1042`, console 3: `0x1043`); transitional console `0x1003`. Match any revision.
- **PCI capability (4.1.4), id `0x09`:** `cfg_type` +3, `bar` +4, `offset` +8 (32), `length` +12 (32). Types: 1 common, 2 notify, 3 ISR, 4 device, 5 PCI access. Use the first of each type; ignore other types and BARs above 5. Notify adds `notify_off_multiplier` +16 (32); a queue's address is `offset + queue_notify_off × multiplier`.
- **Common configuration (4.1.4.3):** `device_feature_select` 0, `device_feature` 4, `driver_feature_select` 8, `driver_feature` 12 (32 each); `config_msix_vector` 16, `num_queues` 18 (16); `device_status` 20, `config_generation` 21 (8); `queue_select` 22, `queue_size` 24, `queue_msix_vector` 26, `queue_enable` 28, `queue_notify_off` 30 (16); `queue_desc` 32, `queue_driver` 40, `queue_device` 48 (64).
- **Status bits (2.1):** ACKNOWLEDGE 1, DRIVER 2, DRIVER_OK 4, FEATURES_OK 8, NEEDS_RESET 64, FAILED 128. A reset writes 0 and has finished when 0 is read back. Order (3.1.1): reset, ACKNOWLEDGE, DRIVER, features, FEATURES_OK and read it back, queues, DRIVER_OK. No notification before DRIVER_OK.
- **Features (6):** INDIRECT_DESC 28, EVENT_IDX 29, VERSION_1 32 (must be accepted when offered), ACCESS_PLATFORM 33. A driver accepts only what is offered.
- **Split queue (2.7):** descriptors 16·N, aligned 16: `addr` 0 (64), `len` 8 (32), `flags` 12, `next` 14 (16); flags NEXT 1, WRITE 2. Available 6 + 2·N, aligned 2: `flags` 0, `idx` 2, `ring` 4. Used 6 + 8·N, aligned 4: `flags` 0, `idx` 2, `ring` 4 of {`id` 32, `len` 32}. Indexes run free and wrap at 65536; the slot is `idx mod N`; N is a power of 2. Descriptors the device reads come before those it writes. Barrier before publishing `idx`.
- **MSI-X (4.1.5.1.2):** write the table entry number and read it back; `0xFFFF` means none, or that it failed. Plain MSI is not described; the fallback is INTx.
- **Console (5.3):** queue 0 receive, 1 transmit for port 0; queues 2 and 3 are control, only with MULTIPORT (feature 1).
- **Block (5.2):** queue 0; `capacity` at configuration 0 (64), in 512-byte sectors; request header `type` 0 (32), reserved 4 (32), `sector` 8 (64), then data, then one status byte the device writes. Types IN 0, OUT 1, FLUSH 4; status OK 0, IOERR 1, UNSUPP 2; FLUSH is feature 9; a flush's sector is 0. For the driver (#70): SIZE_MAX is feature 1 (configuration 8, 32), RO feature 5, BLK_SIZE feature 6 (configuration 20, 32); sectors stay 512 bytes whatever the block size.

**Extract, for `virtio-net` (#87), §5.1.** Virtio id 1: `0x1041`, transitional `0x1000`.
- **Queues:** 0 receives, 1 sends. **Configuration:** address (6 bytes), status u16 (bit 0: link up), pairs of queues u16, MTU u16.
- **Features:** CSUM 0, GUEST_CSUM 1, MTU 3, MAC 5, HOST_TSO4 11, HOST_TSO6 12 (both need CSUM), MRG_RXBUF 15, STATUS 16.
- **Header,** 12 bytes in front of each frame: flags u8 (1 needs a checksum, 2 checksum valid), kind of segments u8 (0 none, 1 TCP over IPv4, 4 over IPv6), length of the headers u16, segment size u16, start and place of the checksum u16 each, number of buffers u16 (0 when sending).
- **Memory for receiving** without TSO and merged buffers: at least 1526 bytes, or the MTU's with the header.

## NVM Express Base Specification 1.4c

- **What:** NVM Express Base Specification, Revision 1.4c (28 June 2021), for the `nvme` driver and the simulated controller (#70).
- **Version:** 1.4c, ratified. Retrieved 2026-12-24.
- **Archived:** `research/local/nvme-base-1.4c/` (not committed: its notice grants no licence to redistribute)
- **Origin:** `https://nvmexpress.org/wp-content/uploads/NVM-Express-1_4c-2021.06.28-Ratified.pdf`

**Extract:**
- **Registers (3.1):** CAP 0 (64: MQES 15:0 less one, TO 31:24 in 500 ms, DSTRD 35:32, CSS 37 NVM, MPSMIN 51:48), VS 8, CC 0x14 (EN 0, MPS 10:7, SHN 15:14, IOSQES 19:16 = 6, IOCQES 23:20 = 4), CSTS 0x1C (RDY 0, CFS 1, SHST 3:2), AQA 0x24, ASQ 0x28, ACQ 0x30 (64). Doorbells from 0x1000: submission queue y at `2y`, completion at `2y + 1`, times `4 << DSTRD`.
- **Command (4.2), 64 bytes:** opcode 0, id 2 (16), namespace 4 (32), PRP1 24, PRP2 32 (64), dwords 10 to 15 from 40. PRP2 is the second page, or a list of pages when there are more than two.
- **Completion (4.6), 16 bytes:** submission head 8 (16), queue 10, command id 12, then phase (bit 0) and status (15:1). The phase starts at 1 and flips at each wrap.
- **Admin commands:** 0x05 create completion queue, 0x01 create submission queue, 0x06 identify (CNS 0 namespace, 1 controller, 2 active list), 0x09 set features. NVM commands: 0 flush, 1 write, 2 read; the count is less one.
- **Identify:** controller MDTS byte 77, namespaces 516 (32), volatile cache 525; namespace size 0 (64), current format 26, attributes 99 (bit 0 write-protected), formats from 128 (metadata size 15:0, block size as a power of 2 in 23:16).

## AHCI and ATA, from the ICH9 datasheet, QEMU and Linux

- **What:** Intel's AHCI 1.3.1 specification could not be downloaded (HTTP 403), nor a complete copy of ATA ACS-3. The `ahci` driver (#70) uses instead the ICH9 datasheet's §14.4 (archived above), and as references QEMU's `hw/ide/ahci-internal.h` (LGPL-2.1-or-later) and Linux's `include/linux/ata.h` (GPL-2.0-or-later).
- **Version:** QEMU `v10.2.1`, Linux `v6.12`. Retrieved 2026-12-24.
- **Linked, not archived:** other projects' source code is read at the pinned origin.
- **Origin:** `https://github.com/qemu/qemu/blob/v10.2.1/hw/ide/ahci-internal.h`, `https://github.com/torvalds/linux/blob/v6.12/include/linux/ata.h`
- **Not checked against the AHCI specification:** the firmware handoff (CAP2 0x24 bit 0; BOHC 0x28: firmware owns 0, system owns 1, busy 4) and the time limits (engines 500 ms, controller reset 1 s, link reset at least 1 ms, handoff 25 ms or 2 s). ICH9 has no handoff register. Check them if a real controller does not start (#137).

**Extract:**
- **Controller (BAR 5):** CAP 0 (S64A 31), GHC 4 (HR 0, IE 1, AE 31), IS 8, PI 0xC. Port n at `0x100 + 0x80 n`: CLB 0, FB 8 (64), IS 0x10, IE 0x14, CMD 0x18 (ST 0, SUD 1, POD 2, FRE 4, FR 14, CR 15; the platform's word that a disk can be taken off the port: hot-plug 18, external 21), TFD 0x20 (ERR 0, DRQ 3, BSY 7), SIG 0x24 (ATA `0x0101`), SSTS 0x28 (DET 3:0, 3 = up), SCTL 0x2C, SERR 0x30, CI 0x38. SCTL's DET changes only while ST is 0.
- **Command:** header dword 0 is the FIS length in dwords, write bit 6 and region count 31:16; then bytes moved, then the table's address. Table: FIS at 0, regions at 0x80 (address, reserved, bytes less one).
- **ATA:** IDENTIFY 0xEC, READ DMA EXT 0x25, WRITE DMA EXT 0x35, FLUSH CACHE EXT 0xEA, STANDBY IMMEDIATE 0xE0 (#72). IDENTIFY words: serial 10 to 19, model 27 to 46, 83 bit 10 48-bit addresses, 100 to 103 size, 106 with 117 and 118 the logical block size.

## GUID partition table and MBR, from Linux and partitioning tools

- **What:** the layout of GPT and MBR partition tables for the Storage subsystem (#71). The UEFI specification could not be read: uefi.org refuses automated downloads (HTTP 403). Instead: Linux's `block/partitions/efi.h` (GPL-2.0-or-later) and `include/linux/msdos_partition.h` (GPL-2.0), and disks made with sgdisk, sfdisk (util-linux 2.41.3) and mformat, on which the reader is tested (`tests/Analyzers/Storage/Fixtures`).
- **Version:** Linux `v6.12`. Retrieved 2026-12-24.
- **Linked, not archived:** other projects' source code is read at the pinned origin.
- **Origin:** `https://github.com/torvalds/linux/blob/v6.12/block/partitions/efi.h`, `https://github.com/torvalds/linux/blob/v6.12/include/linux/msdos_partition.h`

**Extract:**
- **GPT header** (block 1, copy in the last block), little-endian: signature `EFI PART` 0, revision `0x00010000` 8, header size 12, header CRC-32 16 (counted as 0), own block 24, other copy 32, first and last usable 40 and 48, disk GUID 56, entries' block 72, count 80, entry size 84, entries' CRC-32 88. **Entry:** type GUID 0 (zero: unused), unique GUID 16, first and last block 32 and 40 (inclusive), attributes 48, name 56 (36 UTF-16 units).
- **MBR** (block 0): disk signature 440, four entries of 16 bytes at 446 (status 0, type 4, first block 8, blocks 12), `55 AA` at 510. Type `EE` marks a GPT; `05`, `0F` and `85` an extended partition. Each logical partition has a table of its own: entry 0 counts from that table, entry 1 (the next table) from the extended partition's start.

## PCI Express hot-plug slots, from the ICH9 datasheet

- **What:** the slot registers of a PCI Express root port, for `pci`'s native hot-plug (#72). The PCI Express Base Specification is only for members of the PCI-SIG, so it was not read.
- **Source:** the ICH9 datasheet above (316972-004), sections 20.1.24 to 20.1.33. Its ports have no power controller. What a power controller does (slot control bit 10, 1 for off) was observed on QEMU 10.2.1's `pcie-root-port`.

**Extract,** from the start of the PCI Express capability (id `0x10`):
- **Flags** 02h: bit 8, a slot is behind the port. **Link capabilities** 0Ch: bit 20, the port reports whether the link is active. **Link status** 12h: bit 13, it is.
- **Slot capabilities** 14h: bit 0 attention button, 1 power controller, 6 hot-plug capable.
- **Slot control** 18h: interrupts for the button 0, presence 3, command completed 4, all of hot-plug 5, link changes 12; power indicator 9:8 (1 on, 2 blinks, 3 off).
- **Slot status** 1Ah, cleared by writing 1: button pressed 0, presence changed 3, command completed 4, link changed 8; read only: a card is present 6. A new command may be written once the last one has completed.

## FAT32, from Linux and dosfstools

- **What:** the layout of FAT32 and its long names, for the `fat32` driver (#76). Microsoft's FAT32 specification was not read: no copy of Microsoft's own was found, and its licence binds whoever downloads it. Instead: Linux's `include/uapi/linux/msdos_fs.h` (GPL-2.0 with the syscall note) and `Documentation/filesystems/vfat.rst` (GPL-2.0), and volumes made and checked by dosfstools 4.2 and mtools 4.0.49, on which the driver is tested (`tests/Analyzers/FileSystem/Fat`).
- **Version:** Linux `v6.12`. Retrieved 2026-12-26.
- **Linked, not archived:** other projects' source code is read at the pinned origin.
- **Origin:** `https://github.com/torvalds/linux/blob/v6.12/include/uapi/linux/msdos_fs.h`, `https://github.com/torvalds/linux/blob/v6.12/Documentation/filesystems/vfat.rst`

**Extract:**
- **Boot sector:** bytes per sector 11, sectors per cluster 13, reserved sectors 14, FATs 16, root entries 17 (0 on FAT32), sectors 19 or 32, FAT size 22 (0 on FAT32) or 36, flags 40 (bit 7: only the FAT in the low four bits is used), version 42, root cluster 44, FSInfo sector 48, state 65 (Linux sets bit 0 while mounted), label 71 when 66 is `0x29`.
- **FSInfo:** `0x41615252` at 0, `0x61417272` at 484, free clusters 488, last cluster given out 492.
- **FAT:** 28 bits an entry; 0 free, `0x0FFFFFF7` bad, from `0x0FFFFFF8` the end. In entry 1, bit 27 says that the volume was unmounted.
- **Entry** of 32 bytes: name 0 (`E5` free, 0 nothing follows, 5 for `E5`), attributes 11, case bits 12 (8 the base, 16 the extension is in lower case, also its accented letters), created 13 to 17, accessed 18, first cluster 20 and 26, changed 22, size 28.
- **Long name:** parts of 13 UTF-16 units before the short entry, the last first (`0x40`), attributes 15, the short name's checksum at 13. It ends with 0, then `FFFF`.

## RFC 4231: HMAC-SHA-2 test vectors

- **What:** identifiers and test vectors for HMAC with SHA-224, SHA-256, SHA-384 and SHA-512 (M. Nystrom).
- **Version:** December 2005. Retrieved 2026-12-26.
- **Archived:** `research/sources/rfc4231/rfc4231.txt` (unchanged RFCs may be copied and distributed freely).
- **Origin:** `https://www.rfc-editor.org/rfc/rfc4231.txt`.

**Extract, for `DotOS.Crypto` (#108):** all seven cases for the three hashes that it has, in `tests/UserPrograms/Shared/CryptoVectors.cs`. Case 5 gives only the first 16 bytes of each tag. Cases 6 and 7 have a key of 131 bytes, longer than any block, which is hashed first.

## RISC-V IOMMU Architecture Specification, 2026-02-22

- **What:** the ratified specification of the RISC-V IOMMU, version 1.0.1 with its 1.0 extensions. CC BY 4.0, RISC-V International.
- **Version:** release `20260222`. Retrieved 2026-12-26.
- **Archived:** `research/sources/riscv-iommu-20260222/riscv-iommu.pdf`.
- **Origin:** `https://github.com/riscv-non-isa/riscv-iommu/releases/tag/20260222`.

**Extract, for the kernel's IOMMU driver (#73).** Bit numbers are inclusive; memory structures are little-endian unless `fctl.BE`.
- **Registers** (offset, bytes): `capabilities` 0/8, `fctl` 8/4, `ddtp` 16/8, `cqb` 24/8, `cqh` 32/4, `cqt` 36/4, `fqb` 40/8, `fqh` 48/4, `fqt` 52/4, `cqcsr` 72/4, `fqcsr` 76/4, `ipsr` 84/4, `icvec` 760/8, `msi_cfg_tbl` 768. A 32-bit register is accessed with 32 bits only.
- **`capabilities`:** version 7:0 (`0x10` is 1.0), Sv39 9, Sv48 10, Sv39x4 17, Sv48x4 18, MSI_FLAT 22, AMO_HWAD 24, ATS 25, END 27, IGS 29:28 (0 MSI, 1 wired, 2 both), physical address bits 37:32.
- **`ddtp`:** mode 3:0 (0 off, 1 bare, 2 to 4 one to three levels), busy 4, PPN 53:10. Off refuses everything. A change from one level count to another goes through off or bare. A mode that is not supported does not read back. When the mode becomes off, all that was in flight has ended.
- **Directory:** a non-leaf entry has V at 0 and the PPN at 53:10. The leaf entry (device context) has 32 bytes, or 64 when MSI_FLAT. The device id's lowest 7 bits (6 when MSI_FLAT) choose the context, the next 9 the entry above, and the rest the root's.
- **Device context:** words `tc` (V 0, EN_ATS 1, DTF 4, PDTV 5), `iohgatp`, `ta` (PSCID 31:12), `fsc` (mode 63:60: 0 bare, 8 Sv39, 9 Sv48; PPN 43:0); with MSI_FLAT also `msiptp` (0 is off), mask, pattern, and a reserved word.
- **First stage:** the CPU's own page-table format. A request without a process id counts as user mode, so a page needs U, and A and D have to be set already.
- **Commands** are 16 bytes: opcode 6:0, function 9:7. `IOTINVAL.VMA` (1, 0): AV 10, PSCID 31:12, PSCV 32, GV 33, address 63:12 at bits 125:74. `IOFENCE.C` (2, 0): AV 10, PR 12, PW 13, data 63:32, address 63:2 at bits 125:64. `IODIR.INVAL_DDT` (3, 0): DV 33, DID 63:40.
- **`cqb`, `fqb`:** log2 of the size less one 4:0, PPN 53:10. **`cqcsr`, `fqcsr`:** enable 0, interrupt enable 1, memory fault 8, on 16, busy 17; `cqcsr` also time-out 9 and illegal command 10; `fqcsr` overflow 9. The three error bits stop the queue until 1 is written to them.
- **Fault record** of 32 bytes: cause 11:0, transaction type 39:34, device 63:40, address in the third word. Causes: 5 and 7 access faults, 13 and 15 page faults, 256 all refused, 258 no device context.
- **Taking memory back:** clear the entry, `IOTINVAL.VMA`, then `IOFENCE.C` with PR and PW. `cqh` past the fence says that all of it is done, and that what the device had read or written before is too.
- **QEMU 10.2.1:** `-machine virt,iommu-sys=on` puts it at `0x3010000` as `riscv,iommu`, with wired interrupts; `-device riscv-iommu-pci` makes it a PCI function, `riscv,pci-iommu`. In both the PCI host's `iommu-map` (first id, phandle, first device id, count) says who is behind it. It starts by refusing everything, and edk2 2025.11 does not know it, so firmware reads no disk through it unless `-global riscv-iommu.off=off`. With `-device ramfb` the node of the first form is missing from the device tree. A refused read is recorded with the type of a write, and a device without a context with address 0.

## Intel Virtualization Technology for Directed I/O, revision 5.20

- **What:** the specification of VT-d, and of the ACPI table `DMAR`.
- **Version:** April 2026, revision 5.20, order number D51397-019. Retrieved 2026-12-26.
- **Archived locally only:** `research/local/intel-vtd-d51397-019/vtd.pdf` (Intel's terms do not allow copies to be passed on).
- **Origin:** `https://cdrdv2-public.intel.com/919688/D51397-019-vt-directed-io-spec.pdf`.

**Extract, for the kernel's IOMMU driver (#73).** Legacy mode only; chapters 6, 8, 9 and 11.
- **Registers** (offset): capability `0x08`, extended capability `0x10`, global command `0x18` and status `0x1C`, root table `0x20`, fault status `0x34`, control `0x38` (mask at 31), data `0x3C`, address `0x40` and `0x44`, protected memory `0x64`, queue head `0x80`, tail `0x88`, address `0x90`.
- **Capability:** log2 of the domains 2:0 (4 + 2n), write buffer flush needed 4, protected memory 6:5, caching mode 7, widths 12:8 (9 three levels, 10 four), address bits less one 21:16, fault records' offset / 16 33:24, their number less one 47:40. **Extended:** walks are coherent 0, invalidation queue 1. Many client chips have 0 at 0, so tables have to be flushed from the CPU's caches.
- **Global command:** translation 31, root table 30, queue 26, interrupt remapping 25. One bit is changed at a time: status, masked with `0x96FFFFFF`, plus the bit. Invalidation through registers ended with major version 5, so the queue is what works everywhere.
- **Root table:** 256 entries of 16 bytes, one for each bus: present 0, context table 63:12. **Context** of 16 bytes: present 0, type 3:2 (0 translates), tables 63:12; in the second word levels less two 2:0 and domain 23:8.
- **Second stage:** read 0, write 1, address 51:12. An absent entry is not cached, unless caching mode is on: then an opening needs a flush too.
- **Queue descriptors** of 16 bytes: context (type 1, scope 5:4, domain 31:16, source 47:32), TLB (type 2, scope 5:4, drain writes 6 and reads 7, domain 31:16), wait (type 5, write a status 5, data 63:32, address in the second word).
- **Fault record** of 16 bytes: page 63:12; in the second word source 15:0, reason 39:32, type 62 (1 is a read), present 63, which writing 1 clears.
- **`DMAR`:** structures from byte 48, each with type at 0 and length at 2. Unit (0): flags 4 (bit 0: all that no other has), segment 6, registers 8, scopes from 16. Reserved memory (1): segment 6, first byte 8, last 16, scopes from 24. A scope: type 0, length 1, start bus 5, then pairs of device and function; every pair but the last is a bridge whose secondary bus the next is on.

## AMD I/O Virtualization Technology (IOMMU) Specification, 48882 revision 3.05

- **What:** the specification of AMD's IOMMU, and of the ACPI table `IVRS`.
- **Version:** January 2020, revision 3.05-PUB. There are later ones. Supplied by the owner on 2026-12-30, as AMD's site needs a browser.
- **Archived locally only:** `research/local/amd-iommu-48882-3.05/48882_3.05.pdf`, SHA-256 `157168f89db237da86c36eeb21f62ffeb100415558407d0aab61f40d3186d255`.
- **Origin:** AMD's documentation site, publication 48882.

**No extract:** the document's terms do not allow parts of it to be passed on. Where the kernel's IOMMU driver (#73) took what from:
- **Memory formats** (`AmdViFormat`): sections 2.2.2 (device table, and in which order an entry may change), 2.2.3 (page tables), 2.4 (commands), 2.5 with Tables 44 and 55 (events). Table 44 says that an entry without a translation refuses, and logs it.
- **Registers** (`AmdViIommu`): chapter 3, sections 3.3 (capability) and 3.4 (memory-mapped registers). Section 2.5.1 says how the log starts again after an overflow.
- **The ACPI table** (`Ivrs`): chapter 5, with Table 86 (flags of a unit) and Table 95 (settings of a device).

**QEMU 10.2.1** (`https://github.com/qemu/qemu/blob/v10.2.1/hw/i386/amd_iommu.c`): what it does with this is in `.learnings/qemu-hides-an-iommu-in-several-ways.md`.

## Arm System Memory Management Unit version 3, IHI 0070 D.a

- **What:** the specification of the SMMUv3, versions 3.0 to 3.3.
- **Version:** issue D.a, 2020-08-31. There are later ones; what this project uses is in 3.0. Retrieved 2026-12-26.
- **Archived locally only:** `research/local/arm-smmuv3-ihi0070d.a/smmuv3.pdf`.
- **Origin:** `https://documentation-service.arm.com/static/5f901081f86e16515cdc0919`.

**Extract, for the kernel's IOMMU driver (#73).** Non-secure, stage 1 only; chapters 3 to 7.
- **Registers** (offset): IDR0 `0x00`, IDR1 `0x04`, IDR5 `0x14`, CR0 `0x20` and its acknowledgement `0x24`, CR1 `0x28`, CR2 `0x2C`, GBPA `0x44`, IRQ_CTRL `0x50` and `0x54`, GERROR `0x60`, GERRORN `0x64`, STRTAB_BASE `0x80`, its CFG `0x88`, CMDQ base `0x90`, producer `0x98`, consumer `0x9C`, EVENTQ base `0xA0`, IRQ_CFG0 `0xB0`; the event queue's producer and consumer are on the second 64 KiB page, `0x100A8` and `0x100AC`.
- **IDR0:** stage 2 0, stage 1 1, 64-bit tables 3, coherent 4, ATS 10, MSIs 13, table byte order 22:21, two-level stream table 28:27. **IDR1:** stream bits 5:0, log2 of the event queue 20:16 and command queue 25:21, attributes can be overridden 27, fixed queue and table addresses 29 and 30. **IDR5:** output size 2:0, 4 KiB pages 4.
- **CR0:** on 0, event queue 2, command queue 3, check translated requests 4. A change has happened when the acknowledgement shows it. **GBPA:** abort 20, update 31: what happens to devices while the SMMU is off.
- **Start:** GBPA to abort, off, tables and queues, command queue on, invalidate all (`CFGI_ALL`, `TLBI_NSNH_ALL`, `SYNC`), event queue on, SMMU on.
- **Stream table:** a first-level entry has the span 4:0 (log2 of the entries plus 1) and the address 51:6. An entry of 64 bytes: valid 0, configuration 3:1 (5 is stage 1), context descriptor 51:6; second word: how the descriptor is read 7:2, shareability 45:44 (1 as it came).
- **Context descriptor** of 64 bytes: T0SZ 5:0, how tables are read 13:8, no second table base 30, valid 31, output size 34:32, 64-bit 41, record 45, abort 46, own numbers 47, address space 63:48; second word the table base, fourth the memory types as in MAIR.
- **Commands** of 16 bytes: `CFGI_STE` 3 (stream 63:32), `CFGI_ALL` 4 (31 in the second word), `TLBI_NH_ASID` `0x11` (address space 63:48), `TLBI_NSNH_ALL` `0x30`, `SYNC` `0x46`. When the consumer is past a `SYNC`, all before it is done, and what devices had under way through it is over. An error stops the queue: GERROR 0 differs from GERRORN 0.
- **Event** of 32 bytes: number 7:0, stream 63:32; in the second word bit 35 is a read; the address is the third word, for `0x10` translation, `0x11` address size, `0x12` access flag and `0x13` permission. Unknown stream `0x02`, bad stream entry `0x04`.
- **Interrupts** from wires are edge-triggered.

## Arm IO Remapping Table, DEN 0049E.f

- **What:** the ACPI table `IORT`, which says which devices are behind which SMMU.
- **Version:** issue E.f, 2024. Retrieved 2026-12-26.
- **Archived locally only:** `research/local/arm-iort-den0049e.f/iort.pdf`.
- **Origin:** `https://documentation-service.arm.com/static/664381bb38084307512b9c43`.

**Extract, for the kernel's IOMMU driver (#73).**
- **Header:** number of nodes 36, offset of the first 40. **Node:** type 0, length 1 (two bytes), number of mappings 8, their offset in the node 12.
- **SMMUv3** (type 4): registers 16, flags 24 (bit 0: coherent, whatever IDR0 says), interrupts for events 44 and errors 52, 0 for none.
- **PCI root complex** (type 2): segment 28. **Reserved memory** (type 6): number of ranges 20, their offset 24; a range has its address at 0 and length at 8, and takes 20 bytes. Its mappings' outputs are the streams.
- **Mapping** of 20 bytes: first input 0, count less one 4, first output 8, offset of the node it leads to 12, flags 16. A device's id goes through the root complex's mapping to an SMMU, or straight to an ITS when it is behind none.

## xHCI specification 1.2c

- **What:** Intel's register-level specification of USB host controllers, document 868295.
- **Version:** revision 1.2c, October 2025. Retrieved 2026-12-26. SHA-256 `0b06318005c3e0c8b896f2a002c2a3c78426b5fdacac4ad1cc02ffec15835190`.
- **Archived locally only:** `research/local/intel-xhci-1.2c/xhci.pdf`.
- **Origin:** `https://cdrdv2-public.intel.com/868295/xHCI__Rev1.2c.pdf`, linked from Intel's page of USB specifications.

**Extract, for the `xhci` driver (#81).**
- **Starting** (§4.2): halt, `HCRST`, wait for `CNR` to clear; then `CONFIG`, `DCBAAP`, `CRCR`, and `ERSTSZ`, `ERDP`, `ERSTBA` in that order; then `Run`. Ports may be written only while it runs (§5.4.8).
- **The firmware** (§7.1): set the byte at `USBLEGSUP` + 3, wait for bit 0 of the byte at + 2 to clear, turn off the SMIs in `USBLEGCTLSTS` (bits 0, 4, 13 to 15; the events in 29 to 31 are cleared by writing 1).
- **`PORTSC`** (§5.4.8): writing back what was read turns the port off (bit 1) and clears its changes (17 to 23). Only power (9), the indicator (14, 15) and the wake bits (25 to 27) are kept. An event comes only when the first change bit is set, until all are cleared (§4.19.2).
- **A USB 2 port** has to be reset before it is on. **A USB 3 port** comes on by itself; one whose link is Inactive (6) or in Compliance (10) needs a warm reset (bit 31), and does not say that it is connected.
- **Contexts** (§6.2): 32 bytes each, or 64 when `HCCPARAMS1` bit 2 is set. Input: control, slot, endpoint 0. A new slot's output context has to be empty.
- **First packet size** of the default endpoint: 8 for low and full speed, 64 for high, 512 above. A full-speed device says its own in byte 7 of its device descriptor; `Evaluate Context` changes it.
- **`Disable Slot`** (§4.6.4) needs every endpoint stopped or idle: after a transfer that never ended, `Stop Endpoint` goes first.
- **`Enable Slot`** takes the slot type that the port's Supported Protocol capability names (§7.2.2.1.4).

## USB 2.0 and USB 3.2 specifications

- **What:** the USB Implementers Forum's core specifications.
- **Version:** USB 2.0 of 2000, package of 2025-06-03, archive SHA-256 `5fe9c53c04033818af396e8852b3acbca5c3a76ba92fab549fd81cd0ea7b3692`. USB 3.2 revision 1.1, June 2022, archive SHA-256 `a0bd7833e466f8be4e7b2466efa8d051fc6934e4651d588efb72d98144755ddd`. Retrieved 2026-12-27.
- **Archived locally only:** `research/local/usb-if-usb2/`, `research/local/usb-if-usb32/`.
- **Origin:** `https://www.usb.org/sites/default/files/usb_20_20250603.zip`, `https://www.usb.org/sites/default/files/usb_32_202206_1.zip`.

**Extract, for the USB bus layer (#82).**
- **Configuration** (2.0 §9.6.3): type 2, total length at 2, the value that chooses it at 5. **Interface** (§9.6.5): type 4, number 2, setting 3, class 5 to 7. **Endpoint** (§9.6.6): type 5, address 2 (bit 7: it sends), type 3 (2 bulk, 3 interrupt), packet size 4 (bits 0 to 10; 11 and 12 more packets in a microframe), interval 6.
- **Interval:** frames for low and full speed, 2^(n-1) microframes above.
- **USB 3** (3.2 §9.6.7): a companion descriptor, type 30h, follows each endpoint's; the burst is at 2, at most 15.
- **Hubs** (2.0 §11.23.2.1, §11.24.2): descriptor 29h (2Ah for USB 3), ports at 2, time until power is good at 5 in units of 2 ms. Port features: reset 4, power 8, and the changes of connection 16, enable 17, over-current 19, reset 20. A port's status: connected 0, enabled 1, reset 4, low speed 9, high speed 10. The status endpoint sends a bit for each port that changed, bit 0 for the hub.
- **USB 3 hubs** (3.2 §10.16.2.9, §8.9): `SET_HUB_DEPTH` (12) before use. The route has 4 bits for each hub, the first in the lowest.

## USB HID class and usage tables

- **What:** the USB Implementers Forum's Device Class Definition for Human Interface Devices, and the HID Usage Tables.
- **Version:** HID 1.11 of 2001-06-27, SHA-256 `32d5694aa5870b93117aca97f21f3db4943c7ff8288d3a15ceee3feaf4fdec71`. Usage Tables 1.6, SHA-256 `c2fbeeacdfdc813cae684d768aa5baf0a29b37216befca3b9218294d25f72c26`. Retrieved 2026-12-28.
- **Archived locally only:** `research/local/usb-if-hid-1.11/`, `research/local/usb-if-hut-1.6/`.
- **Origin:** `https://www.usb.org/sites/default/files/documents/hid1_11.pdf`, `https://www.usb.org/sites/default/files/hut1_6.pdf`.

**Extract, for `usb-hid` (#83).**
- **HID descriptor** (§6.2.1): type 21h, between the interface's and its endpoints'; pairs of a type and a 16-bit length from byte 6 on, the report descriptor being type 22h. It is read with `GET_DESCRIPTOR` to the interface (81h).
- **Items** (§6.2.2): size in bits 0 and 1 (3 means 4 bytes), kind and tag above; FEh begins a long item, whose second byte is its length. A usage of 4 bytes brings its page.
- **Main item flags** (§6.2.2.5): constant 1, variable 2 (else an array), relative 4.
- **Usages** (§6.2.2.8): with fewer than there are controls, the last is for the rest. Between delimiters are several names for one control, the preferred first.
- **Requests** (§7.2): `SET_IDLE` 0Ah with 0 for reports only on a change, `SET_PROTOCOL` 0Bh with 0 for boot and 1 for report, both to the interface (21h). The formats of the boot protocol are in appendix B.
- **Too many keys** (appendix C): every element of the array is usage 1, and the modifiers are still right.
- **Wheel** (Usage Tables §4.3): more is forward, away from the user, against the usual orientation.

## USB mass storage and SCSI commands

- **What:** the USB Implementers Forum's Mass Storage Class Bulk-Only Transport and Specification Overview, and Seagate's SCSI Commands Reference Manual, which describes SPC and SBC, as T10's own drafts are not public. T10's list of sense codes is.
- **Version:** Bulk-Only Transport 1.0 of 1999-09-31 (as printed), SHA-256 `9137e8eefaf366ba32c7f081719a75a403c48004d47f4252ec36d711dda84a23`. Overview 1.4 of 2010-02-19, SHA-256 `349a15d4283e4a744ee8bce569d6efd5f447e9ea993c03e6fcd9e9d1674d8491`. Seagate 100293068 revision J, SHA-256 `38034051d46f3116bd5385110959f5d8751533ff175ffe0ec7e44a8f78acd019`. Sense codes as of 2024-11-28, SHA-256 `47dca1b2775ecb1cda910ea3d68427e50dfe9628520623efea607578f9ec6bda`. Retrieved 2026-12-28.
- **Archived locally only:** `research/local/usb-if-msc-bbb-1.0/`, `research/local/usb-if-msc-overview-1.4/`, `research/local/seagate-scsi-100293068/`, `research/local/t10-asc-num/`.
- **Origin:** `https://www.usb.org/sites/default/files/usbmassbulk_10.pdf`, `https://www.usb.org/sites/default/files/Mass_Storage_Specification_Overview_v1.4_2-19-2010.pdf`, `https://www.seagate.com/files/staticfiles/support/docs/manual/Interface%20manuals/100293068j.pdf`, `https://www.t10.org/lists/asc-num.txt`.

**Extract, for `usb-storage` (#84).** The transport's numbers are little-endian, those of SCSI big-endian.
- **Command wrapper** (§5.1), 31 bytes: signature 43425355h, tag, length of the data, flags (80h: from the device), unit, length of the command, 16 bytes of command.
- **Status wrapper** (§5.2), 13 bytes: signature 53425355h, the tag, residue, status (0 passed, 1 failed, 2 phase error).
- **Requests** to the interface: reset FFh (21h), and the last unit's number FEh (A1h), which a device with one unit may refuse (§3.2).
- **Status after a halt** (§5.3.3): clear the endpoint and read once more. **Reset recovery** (§5.3.4): the reset, then clear in, then out.
- **Sense data** (SCSI §2.4.1.2): key in byte 2 bits 0 to 3, code in byte 12, qualifier in byte 13. From T10's list: 04h/01h becoming ready, 04h/02h needs a start, 28h/00h may have been changed, 3Ah no medium, 27h write-protected.
- **READ CAPACITY (10)** (§3.22) gives the last block, FFFFFFFFh when it takes READ CAPACITY (16) to say. **MODE SENSE (6)** (§3.11): bit 7 of byte 2 of its header is write protection.

## Intel 82574 gigabit Ethernet controller

- **What:** Intel's specification update (errata), and what Linux's `e1000e` and QEMU's model of the card do. The datasheet (Intel document 82574, revision 3.4) was not to be had: every address of Intel's for it answered 404 on 2026-12-28.
- **Version:** specification update 4.1 of February 2020, document 320709, SHA-256 `8091835a9701b23d3b5ef0a53149c1cf6e97df715945f0a15bc72a0bd99d627d`. Linux v6.18, QEMU v10.2.1. Retrieved 2026-12-28.
- **Archived locally only:** `research/local/intel-82574-specupdate-4.1/`.
- **Origin:** `https://www.intel.com/content/www/us/en/content-details/320709/specification-update-intel-82574-gbe-controller-family.html`; for behaviour only `https://github.com/torvalds/linux/blob/v6.18/drivers/net/ethernet/intel/e1000e/82571.c`, `…/netdev.c`, `…/regs.h`, `…/defines.h`, `…/hw.h`, and `https://github.com/qemu/qemu/blob/v10.2.1/hw/net/e1000e_core.c`. Both are under the GPL; no code was taken.

**Extract, for `e1000e` (#87).** The registers and bits are in `src/User/Drivers/Net/E1000e/Registers.cs`.
- **Reset:** disable interrupts, stop the card's use of memory (`CTRL` bit 2, until `STATUS` bit 19 clears) and sending, wait 10 ms, take the PHY from the firmware (`EXTCNF_CTRL` bit 5), set `CTRL` bit 26, wait for `EECD` bit 9, then 25 ms for the PHY. The address is then in `RAL0` and `RAH0`.
- **To be set after it:** `TXDCTL` bit 22 of both rings, `TARC0` bit 26 with 27 to 30 clear, `CTRL` bit 29 clear, `CTRL_EXT` bit 22 set and 23 clear, `GCR` bit 22, `GCR2` bit 0.
- **Descriptors,** 16 bytes. Sending: address u64, length and command u32, options u32. Command bits: 20 frame data, 24 last, 25 add the CRC, 27 report, 29 this format; option bit 9 inserts a checksum, bit 0 comes back when it is sent. With bit 20 clear it says where checksums go: byte 4 the start, byte 5 the place, both from the start of the frame, command bit 24 for TCP.
- **Receiving:** address u64, zero u64; written back as state u32 at 8 and length u16 at 12. State bits: 0 done, 1 last, 2 not checked, 4 and 5 checksum checked, 29 and 30 it is wrong, 24 to 26, 28 and 31 damaged.
- **Rings:** empty when head and tail are equal, so one descriptor stays free. The tail for receiving is written after `RCTL` enables it.
- **Errata that matter:** 12 (a cause is lost when `ICR` is read with interrupts enabled and none asserted), 17 and 23 (segmentation), 18 (`RCTL.EN` must not be cleared), 20 (the port above must not use L0s, on some chipsets), 21 (a wrong checksum is reported behind long headers), 25 (frames are lost with ASPM L0s).

## USB communication devices: CDC, ECM and NCM

- **What:** the USB Implementers Forum's Class Definitions for Communications Devices, and its subclasses for Ethernet adapters. How QEMU's `usb-net` behaves, for the tests.
- **Version:** CDC 1.2 with errata 1, of 2010-11-03, SHA-256 `38b18b25509dcc906b8dda2b1ac50e1997836f02ed629ad45205d21fe8342f8a`. ECM 1.2 of 2007-02-09, SHA-256 `15c375ee1a846ac8ed735daf882ffe3adc8c0f0178ec56a41d45b74429b7e66d`. NCM 1.0 with errata 1, of 2010-11-24, SHA-256 `baeeddf671f6a763a74cd9e516bf391af777d459a2e3c1cc620962186f4347d5`. Retrieved 2026-12-28.
- **Archived locally only:** `research/local/usb-if-cdc-1.2/`.
- **Origin:** `https://www.usb.org/sites/default/files/CDC1.2_WMC1.1_012011.zip`, `https://www.usb.org/sites/default/files/NCM10_012011.zip`; for behaviour only `https://github.com/qemu/qemu/blob/v10.2.1/hw/usb/dev-network.c`.

**Extract, for `usb-net` (#87).**
- **Interfaces:** control of class 2, subclass 6 (ECM) or 0Dh (NCM); data of class 0Ah. The union descriptor (type 24h, subtype 6) has the control's number at 3 and the others from 4 on (CDC §5.2.3.2).
- **Ethernet descriptor** (ECM §5.4), subtype 0Fh: at 3 the string with the address, 12 hexadecimal digits; at 8 the longest frame. **NCM descriptor** (§5.2.1), subtype 1Ah: at 5 what it can, bit 0 the packet filter.
- **On and off** (ECM §3.3, NCM §7.2): the data interface's setting 0 has no endpoints, and choosing it resets the function. An NCM function takes the size of blocks only there.
- **Requests** to the control interface: packet filter 43h (bit 1 all multicast, 2 its own, 3 broadcast); NCM's block parameters 80h, 28 bytes (§6.2.1), and the most it may send 86h.
- **Frames** in ECM end with a packet that is not full, if need be an empty one.
- **Blocks** (NCM §3): `NCMH`, header length 12, sequence, length of the block, place of the first table. A table: `NCM0`, or `NCM1` with CRCs behind the frames, its length, the place of the next, then place and length of each frame, ended by zeros. What is behind a frame's 14 bytes of header is to be at the remainder that the function gives.
- **Notices** (CDC §6.3), on the control's interrupt endpoint: A1h, then 00h for the link (value 1: up) or 2Ah for the speed (8 bytes, the first four from the network).
- **QEMU's adapter** (`0525:a4a2`): full speed only, RNDIS as its first configuration and ECM as its second.

## RFCs for the Network subsystem

- **What:** the IETF's specifications of the protocols from ARP to TCP, for #88, of DNS and NTP, for #89, of which addresses are local, for #91, and of cryptography, certificates and TLS, for #93. One file for each, `rfc<number>.txt`.
- **Version:** as published; an RFC never changes. Retrieved 2026-12-28 and 2026-12-29.
- **Archived:** `research/sources/rfc-internet/` (unchanged RFCs may be copied and distributed freely).
- **Origin:** `https://www.rfc-editor.org/rfc/rfc<number>.txt`.

| RFC | Subject | SHA-256 |
|---|---|---|
| 768 | UDP | `7dc8880e1ecef9c3f9da0db4b876a16e96bfa4f0953cc9d977d414f8f680c2f0` |
| 791 | IPv4 | `6cfb387fcecfc1b72f2f69343c5b6951b5d263d708162e2b5c66ab8f394f6265` |
| 792 | ICMP | `58714393ded142bacf188d7e8977eef98f4110c4c87ac94595f750df5664c2c6` |
| 826 | ARP | `01bc62fe6a37e90f1246ac43e8e145f1322b4ed1474836145c3da93d2bd3c8a6` |
| 1035 | DNS | `d14ae809fc9b41bbcae26bb38c937c9515808b944f3252b00de9fe0e95f4fdfb` |
| 1122 | requirements for hosts | `9f526e6bebc868324fedb90aebbcf6e5b15c53fd373ca5d5ce1c2cdcd264e04f` |
| 1918 | private IPv4 addresses | `56c43465298772bc4d899923f1785b7b7bf8dd2c9f2f9a53422800ddc5cf9337` |
| 2018 | TCP selective acknowledgement | `0cc70b98e47b37c1b88f1f31237a580afa2283c7b79714fcf81da6e9772a9b97` |
| 2131 | DHCP | `a043b705785b81762505ded4cf71d61392b2b1da2b4ce1e32c13bc984de5f4a5` |
| 2132 | DHCP options | `0cfbedab7cfe859624ae78c07a722bc51bf8ea123a7b43b099fc546ddcf00b90` |
| 2308 | how long it is known that a name is not there | `7fdfca474a92f7dfee13e70998c40c263104087da46cac91944f643562ce3fba` |
| 2365 | groups of IPv4 that stay in a network | `20c5764c2cbbfdacc290c53e9b7998e917f15337fec5a9cc4dc13a604b0bc655` |
| 3056 | 6to4 | `c672c612de45943f713d87565c18296f16e78214476deaba09fc56a37ed0e6d5` |
| 3810 | which groups a host listens to (MLDv2) | `510adaf152cc854cd3d0c6f734bd98c77561e70cbaec5ce4ce594fe9daec771d` |
| 3879 | site-local IPv6 addresses, which were taken back | `ee8dfd618a760cc1619f2bd5dcebd70f8fdeba51e15c7c4601a8c7129f263334` |
| 4443 | ICMPv6 | `f20d1de8878e1142000bfeaa3ad1b0540fab7653a395cf7b07e81d2da2f650bf` |
| 4861 | neighbour discovery for IPv6 | `1a4309c117d765a7c0edfcb2297fc90c3c09f0fcae255f15e53b20748bcc09fb` |
| 4862 | IPv6 address autoconfiguration | `6d3d2af5d2f6c9109b4ebd038ff7a6cec56771bbb0b5d8bd520357e03f097aa2` |
| 5116 | encryption that shows changes, as one interface | `8762fee7c85e682fce609c75e0f5040ee7efa8fca96969ffd85df37585e0eda1` |
| 5280 | X.509 certificates and how a chain is checked | `a2f2628c0a83b873fc4786abd921f9b2c02395954b655d190bf16b831633345d` |
| 5452 | DNS against forged answers | `53af0365af1c491204ae27b523699b7732f79cf606ce84fab3b032df7a966c6b` |
| 5480 | keys of elliptic curves in certificates | `593bf29fd0da2ff8b903c3ebf1c9d189a770039159e2ba46a0c3b91355037f26` |
| 5681 | TCP congestion control | `a2d99a2421d5c57b248394f26ba44fc364aa546680fbf10ff0aa7034dad8b87d` |
| 5722 | overlapping IPv6 fragments | `c92412b441d6abeb820b97d05536fd61c89904131273d8e08ec25be72e2bbb8f` |
| 5869 | HKDF | `7a40eb3835b35fc947eb12a2ed614db079d43b26e50dbc537c31fba16397089c` |
| 5905 | NTP, and SNTP in §14 | `8b7abd903c60202e2953ee012fefa6916666c3b0c71825c748cdd262024fb268` |
| 5961 | TCP against blind attacks within the window | `bba04c91e91f6aa7bd49b491f127bfb3c1280dd22b52f15299d8123f62aab502` |
| 6052 | IPv4 addresses inside IPv6 ones | `f64b4695a351fe5f26698d12e8baefc609c30a8c36d259ace79d0f6e087e4bac` |
| 6066 | TLS's extensions, among them the server's name | `6a33cceaa5e1b6518923d9d04ffaa738bad0417806b3c94a995484e140f5cbc0` |
| 6298 | TCP's retransmission timer | `f3a6d937c0a7653bd431fdbbdcd7920f4e9d9cdb6134fa9db7a74b90d215edf6` |
| 6528 | initial sequence numbers | `1de02139d839860eb49ea553acf75e16b93a6326e4b0eda1ef0daa56433b89da` |
| 6582 | NewReno | `98e24aa8b48d4c8b17b4f51ef7126dae030943cd6e15b658ca99f6c6958650eb` |
| 6598 | addresses behind a provider's NAT | `b04d16c5c98b89324d35dc6dc783eface0bedf94c14c9e289b646d39ea55c4c0` |
| 6675 | loss recovery with selective acknowledgements | `ffe2625e663954fa45cde28ee971e5190b01b98b3ddc1e742c18bdab36396a8c` |
| 6724 | choice of addresses | `deab574626b2bc886748401617f29a33cf97927f3690dba2fb183d31315741f6` |
| 6761 | names with a special use | `549f6635f34eb0da627568657401f0115e8e33c2ba1ba7e37bf14ab27651339e` |
| 6979 | ECDSA without random numbers; only its test vectors are used | `456e8f17558fdbd206f968b96fc6f1b4a71ea331ab30ad17f711ab3adaa7d701` |
| 7217 | stable IPv6 addresses that tell nothing | `00c9bbd863d51112268934a456eea2c5d41a8bc9de9d85ee44895ee3965439e0` |
| 7301 | ALPN, the protocol inside TLS | `ba122aee58871c604c9e98e2c9f81d5042e4056bd497cd41e23ad80fe3123222` |
| 7323 | TCP window scaling and timestamps | `29e07732ea23f4d3e41371be55b767d774b718f054ade161b71f48864f7c2d48` |
| 7346 | how far groups of IPv6 reach | `59d84b87e1c8619ca356e9635d927de9ac8b623d45b67f68d7cacbed283dd707` |
| 7693 | BLAKE2 | `c943754888364fe29bbd0bb3c71c6658ef392371497eaa4a9d9dde015b0721e5` |
| 7748 | X25519 | `279ca0ecc5e92e2962e27b846986aeb74729d9dd34bd4a04a362f80dcb596ad3` |
| 7766 | DNS over TCP | `9fbf70d43e5c423c2464eafd724ef164490b4d8e341e5d9b5fe1023402bb404f` |
| 8017 | RSA, PKCS #1 v2.2 | `1e72dc473d18df3fc5598cdc12795a9f18f36f1aef15abc23a55eb0d58151d11` |
| 8032 | Ed25519 | `ed63657ff389301282b169b0abde9b5dd2c7e4d524fdfa5da6ff3094fc93c4c3` |
| 8106 | servers for names from an IPv6 router | `9a44a5e06d36506da358fa0d62d02f484dd76b4e6ca75920ebda2cfed315ef2f` |
| 8200 | IPv6 | `371ae3f133d562db5d6385e6def4ca9914c4f831be228ea7779fd28799c2f490` |
| 8201 | path MTU discovery for IPv6 | `96c2ea7ac1bf5810f6b817d4ac372a35f68231d2bd0e2675740f1268eb9ac752` |
| 8215 | a prefix for NAT64 inside a network | `119b8f1bc92b600052bb4393f4ea7ff0ee966b473c205f7e8658b4fd54524e1f` |
| 8410 | Ed25519 and X25519 in certificates | `90a0ff0b3dd661d3e26e1873f40f2ca8b41709a7bbd755a1ed3599c4746313d2` |
| 8439 | ChaCha20-Poly1305 | `25bef70fbf7a07ff45c2fe4cb7c6ce954eac687413d8610603268b4e4415324c` |
| 8446 | TLS 1.3 | `47871bc8820a2c3b6ea89f061055577058862cf543686b82d10131239702b3bd` |
| 8448 | whole recorded handshakes of TLS 1.3 | `6564d1376d1ec744fc7a9993da15ebc1b9be361908b166091f47ef605c537fba` |
| 8981 | temporary IPv6 addresses | `18f61209d7abc7a9aa8f758ca823de10c1c3a24b272c4262064b84dd703c9a01` |
| 8985 | finding losses by time, and a probe for the last segment (RACK-TLP) | `5b947b1dad18d60ed4550e36e0f474d1678412a413b4664feb5d1428e27d7c5f` |
| 9293 | TCP | `6d9ac8be4b0286f8c3d337addf442b2eb6a9b14e1366594ea7fbc273f93dc2d9` |
| 9438 | CUBIC | `baa4dd77295e27b9fa5c79993e962e70f728409bd1a48b9029bae4b551b0348a` |
| 9525 | checking a server's name against its certificate | `ed8116c2435376dffe37ec2ca688c3a8515e36820852b29e0b6cdfbe92abd2c5` |

## NIST: signatures, AES and GCM

- **What:** the standards behind `DotOS.Crypto` that are no RFCs, for #93.
- **Version:** as below. Retrieved 2026-12-29.
- **Archived:** `research/sources/nist-crypto/` (works of the United States government, not subject to copyright).
- **Origin:** `https://nvlpubs.nist.gov/nistpubs/`, under `FIPS/` and `Legacy/SP/`.

| File | Subject | SHA-256 |
|---|---|---|
| `NIST.FIPS.186-5.pdf` | ECDSA, and the limits for RSA keys (2023) | `fbb9c7c2ba442f03c57b63b43c888311903c9d0f29f89b06efdebd9b619140c5` |
| `NIST.FIPS.197-upd1.pdf` | AES (2001, updated 2023) | `62c86eb567f13edb8f71826e985da870b04ef6381634f303cdb16e84d47becd1` |
| `nistspecialpublication800-38d.pdf` | GCM (2007) | `d99f3921ccebca049e7522426553aba071dae14ec3d5b6041e8c111a6cb57bba` |

**Test vectors for GCM.** SP 800-38D has none. The two in `CryptoVectors.cs` are cases 4 and 16 of the paper that proposed GCM (McGrew and Viega). The paper is not archived; .NET's `AesGcm` gives the same results.

## Mozilla: the authorities that Firefox trusts

- **What:** `certdata.txt`, NSS's list of authorities, and the form it is written in, for #93.
- **Version:** NSS 3.135, tag `NSS_3_135_RTM` (its list calls itself 2.94). Retrieved 2026-12-29.
- **Origin:** `https://hg-edge.mozilla.org/projects/nss/raw-file/NSS_3_135_RTM/lib/ckfw/builtins/certdata.txt`
- **SHA-256:** `6d177e33ab54b338edfee24dc3868585833636716a320a725137ab4a15927292`; the same file is in `nss-3.135.tar.gz` from `ftp.mozilla.org`.
- **Archived:** no. The build fetches it; its licence is MPL 2.0.

**Extract:**
- A certificate and the trust in it are two objects. They belong together by issuer and serial number, and the second has the SHA-1 of the first.
- `CKA_TRUST_SERVER_AUTH` with `CKT_NSS_TRUSTED_DELEGATOR` is trust for servers.
- `CKA_NSS_SERVER_DISTRUST_AFTER` is a time as text. Certificates that begin after it are not believed, older ones are. 7 of the 113 have one. Whoever takes only the certificates loses that.

## Spleen 2.3.0, the console's font

- **What:** the 8x16 bitmap font of Frederic Cambus's Spleen, BSD 2-Clause licence. A dependency of the image, not a source of facts.
- **Version:** tag `2.3.0`, commit `b2d04a6180d44f47396dc530f3b2ca46b87e618b` (2026-11-17). Retrieved 2026-12-29.
- **Origin:** `https://raw.githubusercontent.com/fcambus/spleen/2.3.0/spleen-8x16.bdf`, SHA-256 `3be74111b39d48647a9a944528bd0bfaf0b926817cf85ff3746658c3f7532147`; `LICENSE` beside it, SHA-256 `f33fe8679d5b2abecc4f1313ce6c6bfa58262964de5f7bca146596a7318047af`.
- **Taken:** the glyphs of the 95 printable ASCII characters, as the table in `src/User/Subsystems/Display/Font.cs`, with the licence there and as `SPLEEN-LICENSE`, which `build/lib/image.sh` puts on every image. The licence asks for both.
- **Why this one:** a licence that allows it in a GPL work, glyphs of exactly 8x16 with no kerning, and still maintained.

**Extract:** in the BDF every glyph has `BBX 8 16 0 -4` and 16 rows of one byte, the highest bit on the left. The font has 1018 characters, for when more than ASCII is wanted.

## DejaVu 2.37, the fonts of windows

- **What:** DejaVu Sans and DejaVu Sans Mono. A dependency of the image, not a source of facts.
- **Version:** 2.37. Retrieved 2026-12-29.
- **Origin:** `https://github.com/dejavu-fonts/dejavu-fonts/releases/download/version_2_37/dejavu-fonts-ttf-2.37.tar.bz2`, SHA-256 `fa9ca4d13871dd122f61258a80d01751d603b4d3ee14095d65453b4e846e17d7`.
- **Archived:** no. The build fetches it. The licence is Bitstream Vera's and Arev's, and DejaVu's own changes are in the public domain; it has to go with the fonts, and a changed font may have neither name in its own.

## OpenType 1.9.1: the tables of a TrueType font

- **What:** the chapters `otff`, `head`, `hhea`, `maxp`, `hmtx`, `loca`, `glyf`, `cmap` and `kern`, for #96.
- **Version:** 1.9.1. Retrieved 2026-12-29.
- **Origin:** `https://learn.microsoft.com/en-us/typography/opentype/spec/` and the chapter's name.
- **Archived:** `research/local/opentype-1.9.1/` (not in the repository).

**Extract:**
- Between two points that are both off the curve there is one on it, in the middle. A contour may have none on it at all.
- `cmap` 4: the first segment whose end is not below the character; `idRangeOffset` counts from its own place. The header's `searchRange` and the like are not to be believed.
- A composite's offset is not scaled with the part unless `SCALED_COMPONENT_OFFSET` says so.

## PSF: fonts of pixels

- **What:** the headers and the Unicode table of PSF 1 and 2, for #96.
- **Origin:** `https://www.win.tue.nl/~aeb/linux/kbd/font-formats-1.html`. Retrieved 2026-12-29. Not archived.

**Extract:** version 1 is always 8 pixels wide, with 256 or 512 characters. After the bitmaps comes, for each one, the list of its characters, ended by 0xFFFF (UTF-8 and 0xFF in version 2); after 0xFFFE (0xFE) come sequences.

## PSCI: starting and stopping CPUs on arm64

- **What:** the function numbers and results of the Power State Coordination Interface (Arm DEN 0022), for #101, from Linux's header for them.
- **Version:** Linux `v7.0`. Retrieved 2026-12-30.
- **Linked, not archived:** `https://github.com/torvalds/linux/blob/v7.0/include/uapi/linux/psci.h`. The specification itself: `https://developer.arm.com/documentation/den0022/latest/`, not retrieved.

**Extract:** `CPU_OFF` is `0x84000002`, and with 64-bit arguments `CPU_ON` is `0xC4000003` and `AFFINITY_INFO` `0xC4000004`. `AFFINITY_INFO` gives 0 on, 1 off, 2 on its way on. 0 is success, and -4 says that the CPU is on already. For #102: `CPU_SUSPEND` is `0xC4000001`; bit 16 of its power state, or bit 30 in the extended format, says that the CPU loses its registers.

## AMD CPPC: a CPU that picks its own speed

- **What:** the registers of AMD's Collaborative Processor Performance Control, for #102, from Linux's headers. The CPUID bit and the registers are also in AMD's processor manuals, not retrieved.
- **Version:** Linux `v7.0`. Retrieved 2026-12-31.
- **Linked, not archived:** `https://github.com/torvalds/linux/blob/v7.0/arch/x86/include/asm/msr-index.h` and `cpufeatures.h` beside it.

**Extract:** CPUID leaf `0x80000008`, EBX bit 27. `CAP1` `0xC00102B0`: lowest performance 7:0, lowest non-linear 15:8, nominal 23:16, highest 31:24. `ENABLE` `0xC00102B1`. `REQ` `0xC00102B3`: **maximum** 7:0, **minimum** 15:8, desired 23:16, energy preference 31:24. Intel's HWP request has the first two the other way round.

## Speculative execution: what Intel, AMD and Arm offer

For #113.

**Intel SDM vol. 4, order 335592-093, "Model-Specific Registers"**
- **Origin:** `https://cdrdv2.intel.com/v1/dl/getContent/671098`. Retrieved 2026-12-30.
- **Archived:** `research/local/intel-sdm-093/vol4.pdf` (not committed, as the other volumes). SHA-256 `79f54b67b9bb3836856f04e0c45f50406c4d4b932c64800eb788b6b705a83dbd`.
- **Extract (table 2-2):** `IA32_SPEC_CTRL` 48H: bit 0 IBRS, 1 STIBP, 2 SSBD, 10 BHI_DIS_S (CPUID 7.2 EDX[4]). `IA32_PRED_CMD` 49H, write-only: bit 0 IBPB. `IA32_ARCH_CAPABILITIES` 10AH: bit 0 RDCL_NO, 1 IBRS_ALL. CPUID 7.0 EDX: 26 IBRS and IBPB, 27 STIBP, 29 `IA32_ARCH_CAPABILITIES`, 31 SSBD.

**AMD 111006-B, "AMD64 Technology Indirect Branch Control Extension", July 2018**
- **Origin:** `https://www.amd.com/content/dam/amd/en/documents/processor-tech-docs/white-papers/111006-architecture-guidelines-update-amd64-technology-indirect-branch-control-extension.pdf`. Retrieved 2026-12-30.
- **Archived:** `research/local/amd-managing-speculation/111006-indirect-branch-control-extension.pdf` (not committed). SHA-256 `cc7edfb1e29fcb435ead6ed162e50e6ee82e3e6ccb79436b4a86a7a59fe45fe9`.
- **Extract:** the same two MSRs, under other CPUID bits: `8000_0008` EBX 12 IBPB, 14 IBRS, 15 STIBP, 16 and 17 for the two that are meant to stay on. IBRS has to be written again on each entry unless bit 16 is set. IBPB does not promise to clear the return stack on every CPU; 32 calls do.
- **Automatic IBRS:** CPUID `8000_0021` EAX[8] (APM vol. 3, above) and EFER bit 21, the latter from Linux's patch for it, `https://github.com/torvalds/linux/commit/e7862eda309ecfccc36bb5558d937ed3ace07f3f`. APM vol. 2, which has it too, could not be downloaded.

**Arm DEN0028F, "SMC Calling Convention" 1.5**
- **Archived:** `research/local/arm-smccc-den0028/DEN0028F.pdf` (not committed). Retrieved 2026-12-30. SHA-256 `76380b6a5a262b5809f853c266a8ccefa58a7cb951212c5e9759e1b56df78abf`.
- **Extract:** `SMCCC_VERSION` `0x80000000`, `SMCCC_ARCH_FEATURES` `0x80000001`, `SMCCC_ARCH_WORKAROUND_1` `0x80008000`, `_3` `0x80003FFF` (which does what `_1` does and more). Asked about a workaround, `ARCH_FEATURES` says 0 if this CPU needs the call, 1 if it does not, and less than 0 if there is none.

**Which of Arm's cores Meltdown affects:** only Cortex-A75, says Trusted Firmware-A's advisory TFV-6, `https://trustedfirmware-a.readthedocs.io/en/v2.8/security_advisories/security-advisory-tfv-6.html`. Arm's own table was not found.

## Arm pointer authentication: registers and hints

- **What:** Linux v6.12, `arch/arm64/include/asm/sysreg.h`, `arch/arm64/tools/sysreg` and `arch/arm64/include/asm/kvm_arm.h`, GPL-2.0. Linked, not archived. Retrieved 2026-12-31.
- **Origin:** `https://github.com/torvalds/linux/tree/v6.12/arch/arm64`

**Extract, for `Hal/Arm64/Macros.S` and `Entry.S` (#105):**
- `APIAKeyLo_EL1` is S3_0_C2_C1_0 and `APIAKeyHi_EL1` S3_0_C2_C1_1; `SCTLR_EL1.EnIA` is bit 31; `ID_AA64ISAR2_EL1` is S3_0_C0_C6_2.
- `HCR_EL2.APK` is bit 40 and `API` bit 41: without them PAC below EL2 traps to EL2. Linux sets both whether the CPU has PAC or not.

## UEFI Secure Boot: signatures, variables and Limine's part

- **Limine 12.11.3**, `USAGE.md`, `common/lib/config.c`, `common/lib/uri.c`, `common/protos/chainload.c`, `common/menu.c` (#166), `host/limine.c`: linked, not archived, `https://github.com/limine-bootloader/limine/tree/v12.11.3`. Retrieved 2026-12-31. What was taken from them is in `.learnings/limine-seals-one-config-per-loader.md`.
- **The signature's and the variable store's layouts** in `tools/Sign/Authenticode.cs` and `FirmwareVariables.cs` were written from memory of Microsoft's Authenticode format and edk2's `AuthenticatedVariableFormat.h`, not from an archived source. They were checked by what reads them: sbverify, and QEMU's edk2 firmware for x64 and arm64.

## Raspberry Pi 3 and Zero 2 W: boot and Broadcom's peripherals

**"BCM2835 ARM Peripherals", Broadcom, 6 February 2012**
- **Origin:** `https://datasheets.raspberrypi.com/bcm2835/bcm2835-peripherals.pdf`. Retrieved 2026-12-31. The BCM2837 has the same devices, from `0x3F000000` and not `0x20000000`.
- **Archived:** `research/local/broadcom/bcm2835-peripherals.pdf` (not committed: all rights reserved). SHA-256 `5e446658d154c4447381ef62c1a3ce4102715e437fe488e2b93e798b60c4004e`.
- **Extract:** chapter 6 GPIO (function select, pull-ups), chapter 7 interrupts (pending, enable and disable registers from `+0x200`), chapter 13 the PL011.

**"Quad-A7 control", rev. 3.4, Broadcom, 18 August 2014** (the BCM2836's local peripherals; the BCM2837 has them too)
- **Origin:** `https://datasheets.raspberrypi.com/bcm2836/bcm2836-peripherals.pdf`. Retrieved 2026-12-31.
- **Archived:** `research/local/broadcom/bcm2836-peripherals.pdf` (not committed). SHA-256 `8eae4db439d768de5b069900c1e5040607cb54704d063b39802dac185ffafad2`.
- **Extract:** chapter 4: timer and mailbox interrupt control, interrupt sources, mailboxes, routing of the devices' interrupt.

**The boards' device trees**, raspberrypi/firmware 1.20260915, commit `6f0881cba8bea8ec24956a5718714730e9936ec5`: pinned in `build/pi.env`, never committed.

**From memory of the following, not archived**, and checked only by QEMU's `raspi3b` taking it:
- the image header and the CPU's state at entry: Linux `Documentation/arch/arm64/booting.rst`
- the VideoCore's mailbox and its tags: the raspberrypi/firmware wiki, "Mailbox property interface"
- the random number generator's registers: Linux `drivers/char/hw_random/bcm2835-rng.c`

**The BCM2835's watchdog and reset registers** (its manual leaves them out)
- **What:** Linux v6.18, `drivers/watchdog/bcm2835_wdt.c`, GPL-2.0+. Linked, not archived, no code taken. Retrieved 2026-12-31.
- **Origin:** `https://github.com/torvalds/linux/blob/v6.18/drivers/watchdog/bcm2835_wdt.c`
- **Extract, for `BroadcomWatchdog` (#131):** in `brcm,bcm2835-pm`, `RSTC` is at `0x1C`, `RSTS` at `0x20` and `WDOG` at `0x24`. Every write has `0x5A` in its top byte. `WDOG` counts ticks of 1/65536 s in 20 bits. `RSTC` bits 5:4 = 2 make it reset the chip. `RSTS` `0x555`, partition 63 spread over the even bits, has the firmware halt. QEMU v10.1.0 (`hw/misc/bcm2835_powermgt.c`) resets or ends at the write to `RSTC`, by the same mark, and ignores the time.

**The USB network chips LAN9514 (SMSC95xx) and LAN7515 (LAN78xx)**
- **What:** Linux v6.18, `drivers/net/usb/smsc95xx.c` and `.h`, `lan78xx.c` and `.h`, `arch/arm/boot/dts/broadcom/bcm283x-rpi-lan7515.dtsi` and `Documentation/devicetree/bindings/net/microchip,lan95xx.yaml`, GPL-2.0. Linked, not archived, no code taken. Retrieved 2026-12-31.
- **Origin:** `https://github.com/torvalds/linux/tree/v6.18/drivers/net/usb`
- **Extract, for `src/User/Drivers/Net/MicrochipNet` (#134):** registers are read and written by vendor requests A1h and A0h. A frame that arrives has a head of 6 or 10 bytes and is a multiple of four from the next; one that is sent has a head of 8. Both PHYs are at address 1. The LAN78xx takes another speed only while its receiver and sender are off. The board's tree names the chip `usb424,ec00` or `usb424,7800` and gives its port on each hub.
- **Not checked against:** a document of Microchip's, or a board. That Raspberry Pi's firmware fills in `local-mac-address` follows from the tree's alias `ethernet0`, and is to be seen on a board (#137).

**The DesignWare USB 2.0 controller, DWC2** (Synopsys gives its databook only to customers)
- **What:** Linux v6.18, `drivers/usb/dwc2/` (`hw.h`, `core.c`, `hcd.c`, `hcd_intr.c`, `params.c`), BSD-3-Clause or GPL-2.0-or-later; QEMU v10.1.0, `hw/usb/hcd-dwc2.c`, GPL-2.0-or-later; and for the power, raspberrypi/linux, `drivers/pmdomain/bcm/raspberrypi-power.c`, GPL-2.0. Linked, not archived, no code taken. Retrieved 2026-12-31.
- **Origin:** `https://github.com/torvalds/linux/tree/v6.18/drivers/usb/dwc2`, `https://github.com/qemu/qemu/blob/v10.1.0/hw/usb/hcd-dwc2.c`, `https://github.com/raspberrypi/linux/blob/7c387778acd35e69b71d020d996cd8ddd3c8cdf6/drivers/pmdomain/bcm/raspberrypi-power.c`
- **Extract, for `src/User/Drivers/Bus/Dwc2` (#132):** the registers and their bits. On the BCM2835: a receive FIFO of 774 words, and bit 4 of `GAHBCFG`, which only this chip has. In DMA mode every outcome comes with "channel halted"; bulk and control endpoints that NAK are repeated by the controller, interrupt endpoints and split transactions are not. The packet count tells how much went through, since QEMU does not update the packet ID. USB is device 3 of the mailbox's `SET_POWER_STATE`.
- **Not checked against:** a document of the maker's, or a board.

**The BCM2835's SD host controller, "sdhost"** (Broadcom's manual leaves it out)
- **What:** Linux v6.18, `drivers/mmc/host/bcm2835.c`, GPL-2.0; and QEMU v10.1.0, `hw/sd/bcm2835_sdhost.c`, GPL-2.0-or-later. Linked, not archived, no code taken. Retrieved 2026-12-31.
- **Origin:** `https://github.com/torvalds/linux/blob/v6.18/drivers/mmc/host/bcm2835.c`, `https://github.com/qemu/qemu/blob/v10.1.0/hw/sd/bcm2835_sdhost.c`
- **Extract, for `bcm-sdhost` (#133):** the registers and their bits. The divider holds the divisor less 2, and "slow card" has it count at any speed. `SDEDM` has the state in bits 3:0 and the FIFO's fill in 8:4, and its thresholds have to be 4 because of a fault in the chip. After a run of blocks the state stays at read-wait or write-start until it is forced back.
- **SD protocol:** from memory of the SD Association's "Physical Layer Simplified Specification", which asks for an agreement before a download. Checked by QEMU's card only.

**`config.txt`**
- **What:** Raspberry Pi's documentation, `documentation/asciidoc/computers/config_txt/`, CC BY-SA 4.0. Linked, not archived. Retrieved 2026-12-31.
- **Origin:** `https://github.com/raspberrypi/documentation/tree/691dd2728542b8fe9942d92e195616a04547ee27`
- **Extract, for `build/pi-config.txt` (#129):** `arm_64bit` is 0 by default on these boards. `initramfs` takes no `=`. A line ends after 98 characters. `core_freq` is 400 on the Pi 3, 3A+, 3B+ and Zero 2 W, its minimum 250, and `core_freq_fixed=1` keeps it at the higher.

## Cortex-A53 errata 835769 and 843419

- **Primary:** Arm, "Cortex-A53 MPCore Software Developers Errata Notice", ARM-EPM-048406. Not retrieved: the conditions were taken from LLVM.
- **What:** LLVM 21.1.0, `llvm/lib/Target/AArch64/AArch64A53Fix835769.cpp` and `lld/ELF/AArch64ErrataFix.cpp`, Apache-2.0 with LLVM exceptions. Linked, not archived. Retrieved 2026-12-31.
- **Origin:** `https://github.com/llvm/llvm-project/tree/llvmorg-21.1.0`

**Extract, for `tools/CortexA53` (#244):**
- 835769: a load, store or prefetch, then `MADD`, `MSUB`, `SMADDL`, `SMSUBL`, `UMADDL` or `UMSUBL` with a 64-bit result and an addend other than `XZR`.
- 843419: `ADRP` at page offset `0xFF8` or `0xFFC`; a load or store that does not write its register; optionally one more instruction, which is not a branch; a load or store with an unsigned offset by that register. lld leaves out the notice's "sequence 2", as unlikely in compiled code; so does our tool.
