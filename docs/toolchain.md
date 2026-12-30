# Toolchain

How DotKernel images are built: the tools and versions pinned, and the exact flags that work. [Plan §4](PLAN.md#4-toolchain-and-build-pipeline) states the intent; this document records what M0 confirmed. No step depends on a particular build host. Each tool below is looked up on `PATH`, or through the SDK, at build time.

## Versions and pins

| Tool | Version | Pinned in | Notes |
|---|---|---|---|
| .NET SDK | 11.0.101 (`rollForward: latestPatch`) | `global.json` | Provides `dotnet build` and the C# compiler. 11.0.101 is the 11.0.1 security release (2026-12-08); the pin refuses the older, affected 11.0.100. |
| ILCompiler (`ilc`) | 11.0.1 exactly | `build/ilcompiler/IlCompiler.Restore.csproj` (`IlcVersion`) | The version SDK 11.0.101 bundles for net11.0 (`KnownILCompilerPack` in the SDK's `Microsoft.NETCoreSdk.BundledVersions.props`). The package is `runtime.<host RID>.Microsoft.DotNet.ILCompiler`; the host RID comes from the SDK (`NETCoreSdkPortableRuntimeIdentifier`), and one host package targets every architecture. |
| riscv64 JIT (`libclrjit_unix_riscv64_<host>.so`) | `dotnet/runtime` tag `v11.0.1`, commit `ee358105ac01…` | `build/clrjit.env` | Built from source by `build.sh`, because ILCompiler's package has no riscv64 JIT. The tag must equal `IlcVersion`; see [riscv64 JIT](#riscv64-jit). |
| Microsoft.CodeAnalysis.CSharp | 5.12.0 | `tools/Directory.Packages.props`, `tests/Directory.Packages.props` | The kernel's analyzer and its tests ([Allocation sites](#allocation-sites-dk0001)); the version of SDK 11.0.101's compiler. Bump it with the SDK. |
| xUnit v3 | 4.0.4 | `tests/Directory.Packages.props`, `tests/Integration/packages.lock.json` | Test-only. Runs on Microsoft Testing Platform, selected in `global.json`. |

## Commands

| Command | Does |
|---|---|
| `build/build.sh --arch x64\|arm64\|riscv64\|all` | `all` means every active architecture: x64, arm64 and riscv64 (riscv64 with the [riscv64 JIT](#riscv64-jit)). For each it compiles the C# to IL, then the IL to `out/<arch>/obj/kernel.o`, assembles the entry stubs and links `out/<arch>/kernel.elf`. Also compiles the runtime helper probe to `out/<arch>/probe/probe.o` (see [Runtime helpers](#runtime-helpers)). Then fetches Limine, builds `out/disk.img`, `out/disk-test.img` and one `out/disk-test-<scenario>.img` per [test scenario](#traps) from every kernel built, so an image boots only the architectures of the last build, and compiles `build/tools/FindFirmware.cs` for `run.sh`. |
| `build/run.sh --arch x64\|arm64\|riscv64 [--test \| --scenario NAME \| --image FILE] [--iommu] [--gdb-port N] [--deploy-port N] [-- <QEMU arguments>]` | Boots `out/disk.img` (or `FILE` with `--image`, which alone keeps what the system writes, `out/disk-test.img` with `--test`, `out/disk-test-NAME.img` with `--scenario NAME`) under QEMU with the serial port on the terminal, and exits with QEMU's status. See [Running under QEMU](#running-under-qemu). |
| `build/debug.sh --arch x64\|arm64\|riscv64 [--test] [--gdb-port N]` | Starts `run.sh` paused with the gdbstub on `127.0.0.1:N` (default 1234), then attaches GDB with the kernel's symbols. See [Source-level debugging](#source-level-debugging). |
| `build/pack.sh [--version V] [--output DIR]` | Packs `DotKernel.Sdk`, `DotKernel.Sdk.Testing`, `DotKernel.Templates` and `DotKernel.Dk` at one version (default: `sdk/Directory.Build.props`) into a local package source (default `out/packages`). See [SDK, templates and dk](#sdk-templates-and-dk). |
| `dotnet dk image\|run\|deploy …` | The `dk` tool, installed as a local tool from that source: `dk image [--arch A] [--app PROJECT_DIR]…` runs `build.sh` with each app added to the initrd; `dk run --arch A [--smp N] [--scenario NAME] [--deploy-port N]` runs `run.sh`; `dk deploy PACKAGE [--port N]` installs a package in a machine that runs ([Packages](#packages)). `--print` shows the command instead. |
| `build/test.sh` | `build.sh --arch all`, then `dotnet test` on `tests/Host`, `tests/Analyzers` and `tests/Integration`. Extra arguments go to every `dotnet test` run. |

## C# to IL

Every project compiled into an image imports `src/Directory.Build.props`: no BCL (`NoStdLib`, `NoConfig`, `DisableImplicitFrameworkReferences`), `RuntimeMetadataVersion=v4.0.30319`, `AllowUnsafeBlocks`, `LangVersion=preview`, `UseRuntimeAsync=false`, deterministic builds, and warnings as errors. `DotKernel.Corlib` is the only referenced assembly.

`src/Kernel/DotKernel.Kernel.csproj` takes `-p:KernelArch=x64|arm64`. It compiles `Core/**`, `Hal/Common/**` and `Hal/X64/**` or `Hal/Arm64/**`, and writes to `bin/<arch>/` and `obj/<arch>/`, so builds for different architectures never share output. Any other value stops the build.

C# 15's `updated-memory-safety-rules` feature is not set: SDKs 11.0.100 and 11.0.101 accept the flag but do not enforce it (`.learnings/updated-memory-safety-rules-not-enforced.md`).

## IL to ELF: ILC flags

`build/lib/ilc.sh` writes the flags to a response file beside each object (`out/<arch>/obj/kernel.ilc.rsp`), so every build records exactly what it ran.

| Flag | Why |
|---|---|
| `--systemmodule:DotKernel.Corlib`, `-r:<DotKernel.Corlib.dll>` | Our corlib replaces `System.Private.CoreLib` (plan D3). |
| `--targetos:linux` | The only OS target whose object format, ELF, exists for all three architectures (plan D2). We link the objects ourselves, so no Linux library is involved. |
| `--targetarch:x64` / `arm64` / `riscv64` | One object per architecture, from the same IL. One host `ilc` emits all three. |
| `--instruction-set:x86-64-v2,-optimistic` / `armv8-a,-optimistic` / `base,-optimistic` | The .NET 11 baselines (plan §4, §17). ILC's riscv64 `base` is RV64GC: the objects carry RVC and the double-float ABI (`e_flags` 0x5, checked by `ElfObjectTests`); Zba, Zbb, Zbs and Zicond are left out. `-optimistic` turns off code that checks CPU features at run time through a variable the .NET runtime fills in at startup, which the kernel has no reason to provide. |
| `-O` | Optimised code. It also turns on the IL scanner and compile-time static preinitialisation, which the kernel relies on (plan M3). |
| `-g` | DWARF debug information, for source-level GDB (plan §16). |
| `--nativelib` | Library mode: no `main`, no runtime startup code. `[UnmanagedCallersOnly(EntryPoint = …)]` methods become global symbols; the kernel's is `kmain`. |
| `--stacktracedata:none`, `--reflectiondata:none` | No stack-trace or reflection metadata; the kernel uses neither. |
| `--jitpath:<.cache/clrjit/…/libclrjit_unix_riscv64_<host>.so>` | riscv64 only: the JIT ILC's package lacks, built from source ([riscv64 JIT](#riscv64-jit)). x64 and arm64 use the package's own JITs. |

## Host tools

`build.sh` checks for each tool on `PATH` before it starts and names the package that provides a missing one. No path is hard-coded.

| Tool | Used for | Confirmed with |
|---|---|---|
| `clang` | Assembling `src/Kernel/Hal/**/*.S` | 21.1.8 |
| `ld.lld` | Linking `kernel.elf` | 21.1.8 |
| `bzip2` | Unpacking the fonts of windows | 1.0.8 |
| `sgdisk` | Partitioning the disk image | 1.0.10 |
| `mformat`, `mcopy` (mtools) | Formatting the ESP and copying files into it, without mounting anything | 4.0.49 |
| `curl`, `sha256sum` or `shasum` | Fetching and checking Limine | |
| `qemu-system-x86_64`, `qemu-system-aarch64`, `qemu-system-riscv64` | `run.sh` (riscv64 also needs OpenSBI, which QEMU loads with `-bios default`, and edk2's `RISCV_VIRT_CODE.fd`) | QEMU 10.2.1, OpenSBI 1.8.1, edk2 2025.11 |
| `gdb-multiarch`, or `gdb` for the host's own architecture | `debug.sh`, `GdbSourceSteppingTests`, `GdbServerTests` and `DebugTests` (which need `gdb-multiarch`) | 17.1 |
| `llvm-objdump` | `RedZoneTests` | 21.1.8 |
| `git`, `cmake`, `make`, `python3` | Building the [riscv64 JIT](#riscv64-jit), once per pin. Linux hosts only (WSL on Windows); x64 and arm64 builds do not need them | git 2.53, CMake 4.2.3, GNU Make 4.4, Python 3.14 |

## Assembly and linking

**Assembly is only for what C# cannot do** (plan §21, decided 2026-12-17): privileged instructions, trap entry and exit, the context switch, entry stubs, and helpers with ILC's own register contracts. Each architecture has a budget of instruction lines (comments, labels and directives not counted) that `AssemblyBudgetTests` enforces; lower it in the change that removes assembly.

**The reduction pass** (#114, 2026-12-19) took the budgets from 884, 1,017 and 1,074 to 654 x64, 644 arm64 and 515 riscv64:
- **Register runs.** Saves, restores, fills and checks of numbered registers are written once, as `.irp` loops and the macros in `Hal/<Arch>/Macros.S`: `EACH`/`EACH_DOWN` (riscv64), `PAIRS` (arm64 `stp`/`ldp`, any step), `STORE_EACH`/`LOAD_EACH`/`WITH`/`FROM`/`PUSH_CFI`/`POP_CFI` (x64). A file includes its architecture's `Macros.S`, which assembles to nothing on its own and counts toward the budget like any other file.
- **Wrappers.** A function of one instruction and a return is one `LEAF` (or, on x64 with CFI, `LEAF_CFI`) line; such a macro takes exactly one instruction.
- **Proof.** Each rewritten object assembled to the same section contents, relocations and symbols as before, compared with `llvm-objdump -s -r` on every architecture. The trap stubs, trap entry and exit, context switches and `Cpu.S` wrappers are unchanged in their bytes.
- **Moved to C#.** `user-syscalls` keeps only its register check in `UserTest.S`. The status of each refused call is checked by `kernel-tests syscall-statuses` (`SyscallStatusTests`), which the scenario runs after it.
- **Kept in assembly.** The fault cases of `user-faults` stay: each is the one instruction being tested (`ud2`, `hlt`, `int3` and the others), and the kernel checks each fault's address against a layout it controls.

`build/lib/link.sh` assembles `Hal/Common/*.S` and `Hal/<Arch>/*.S` with `clang --target=x86_64-unknown-elf|aarch64-unknown-elf|riscv64-unknown-elf -c -g -nostdinc -Werror`, then links them with `kernel.o`. riscv64 adds `-march=rv64gc -mabi=lp64d`: the assembly must use the same ISA and the double-float ABI as ILC's objects (`e_flags` 0x5), because lld refuses to link objects with different float ABIs.

```
ld.lld -nostdlib -static -z max-page-size=4096 -z noexecstack --orphan-handling=error --fatal-warnings -L src/Kernel/Linker -T <arch>.ld
```

| Flag | Why |
|---|---|
| `-nostdlib -static` | No C library and no dynamic linker; every symbol comes from the kernel's own objects. An undefined symbol fails the link. |
| `-z max-page-size=4096` | Segments aligned to 4 KiB pages instead of lld's 64 KiB default on arm64, so the layout is the same on every architecture. |
| `--orphan-handling=error` | Any input section the script does not place fails the link, so a new section from a newer ILC cannot land somewhere by accident (`.learnings/lld-orphan-handling-names-linker-tables.md`). |
| `--fatal-warnings` | Warnings fail the build, as they do for C#. |

`src/Kernel/Linker/common.ld` is shared; `x64.ld`, `arm64.ld` and `riscv64.ld` add the output format and `ENTRY(_start)`, and `riscv64.ld` also places lld's `.riscv.attributes`, unloaded (`.learnings/lld-orphan-handling-names-linker-tables.md`). The kernel is linked at `0xffffffff80000000`, the top 2 GiB (plan D10). Text, read-only data and writable data are three `PT_LOAD` segments, R+X, R and R+W, each on a fresh page, so no page is both writable and executable (plan P1). ILC's sections map as follows:

| ILC section | Placed in |
|---|---|
| `__managedcode`, `.text` | `.text` (R+X) |
| `.rodata`, `.dotnet_eh_table`, `.eh_frame` | read-only segment |
| `.limine_requests_start`, `.limine_requests`, `.limine_requests_end` | start of `.data`, in that order, kept even though nothing refers to them |
| `.data`, `__modules` | `.data` (R+W) |
| `.bss` | `.bss` (R+W) |
| `.debug_*`, `.comment` | not loaded; kept for GDB |
| `.tdata`, `.tbss`, `.note.GNU-stack` | discarded. ILC always emits a small `.tdata` for its thread-static storage. The kernel bans `[ThreadStatic]` (plan M3), so code that refers to it fails the link instead of using a TLS segment the kernel never sets up. |

### Entry stubs

Each architecture has a small assembly entry point, `_start`, that does only what must happen before C# runs, then calls `kmain(Requests*, ImageLayout*)`. Every stub moves onto the kernel's own 16 KiB boot stack (`Hal/Common/BootStack.S`), because Limine's stack is bootloader-reclaimable memory; it has the shape of every kernel stack, with an unmapped guard below it ([Threads and context switch](#threads-and-context-switch)). `ImageLayout` (`Hal/Common/ImageLayout.S`) carries addresses only the linker knows, such as the boot stack's bounds:

- **x64** (`Hal/X64/Entry.S`): enables SSE (`CR0.EM` clear, `CR0.MP`, `CR4.OSFXSR` and `CR4.OSXMMEXCPT` set), switches stacks and clears `rbp` so backtraces end there.
- **arm64** (`Hal/Arm64/Entry.S`): enables FP/SIMD in `CPACR_EL1`, checks that Limine used 4-level paging, and maps the PL011 UART's page through TTBR0 as Device-nGnRnE, since Limine maps no MMIO (`.learnings/limine-arm64-entry-state.md`). It works at EL1, and at EL2 with VHE.
- **riscv64** (`Hal/RiscV64/Entry.S`): sets `sstatus.FS` to Initial, since Limine enters with floating point off, switches stacks and clears `s0` and `ra` so backtraces end there. It maps nothing (`.learnings/limine-riscv64-entry-state.md`).

The serial console is COM1 (`0x3F8`, 115200 8N1, `Hal/X64/Com1Console.cs`) on x64 and the PL011 at `0x0900_0000` (QEMU `virt`, `Hal/Arm64/Pl011Console.cs`) on arm64, reached through the `IHalPlatform` contract (plan §3.1). Both are polled. They are early, fixed-address consoles for M0; the HAL will find the real devices from ACPI or the device tree later. riscv64 writes through the SBI debug console (`sbi_debug_console_write_byte`, `Hal/RiscV64/Sbi.cs`), which needs no MMIO mapping, and falls back to the legacy SBI putchar on firmware without it. Firmware can leave the console mid-line (riscv64's edk2 ends on a prompt with no newline), so the kernel prints an empty line first.

**CPU detection on riscv64.** S-mode cannot read `misa`. `RiscV64Cpu.Detect` takes the vendor and architecture IDs from SBI and the ISA from the boot hart's node in the device tree Limine reports (`riscv,isa-extensions`, or the older `riscv,isa` string), through `Hal/Common/DeviceTree/` and `Hal/RiscV64/RiscVIsa.cs`, both host-tested. Without a device tree the ISA is unknown and boot stops: `boot stopped: CPU lacks RV64GC`. The protection it turns on is `sstatus.SUM` clear, reported as `SUM off`.

### Traps

Every exception reaches `dk_trap_dispatch` (`Core/Traps/TrapDispatcher.cs`) with a pointer to the registers the stub saved. The dispatcher has the HAL decode the trap into portable terms (`IHalTrap.Decode`, `TrapInfo`) and [panics](#panics), which prints it, the registers and a backtrace, and stops with `boot stopped: unhandled trap`. A trap taken while one is being reported stops at once with `boot stopped: trap while handling a trap`.

**Returning from a trap (M4).** When the dispatcher returns, the stub restores every register it saved and returns to the interrupted code (`iretq`, `eret`, `sret`). Every stub saves the FP/SIMD state beside the general registers, because C# code uses FP/SIMD registers anywhere and the trap's own C# would otherwise overwrite them (plan §20). Each architecture turns FP/SIMD on in its entry stub, before any trap can happen. So far a breakpoint (`int3`, `brk #0`, `ebreak`, decoded as `TrapKind.Breakpoint`) is the only trap that returns, and only while a test hook is installed (`TrapDispatcher.BreakpointHook`). `IHalTrap.ResumePastBreakpoint` then moves the saved pc past it: unchanged on x64, where #BP already reports the next instruction; +4 on arm64; +2 or +4 on riscv64, because `ebreak` may be the compressed `c.ebreak`. The `fp-trap` scenario (`Core/Boot/TrapScenarios.cs`, `Hal/<Arch>/TrapTest.S`) loads patterns into the general registers, every FP/SIMD register and the FP control register, takes a breakpoint whose hook clobbers every register a callee may change, and checks them afterwards. `TrapReturnTests` runs it on every architecture, and on x64 also without XSAVE.

```
trap: memory fault
  cause: #PF page fault (vector 0x0e)
  access: write of 0xffffffff80001ce0, permission denied
  pc: 0xffffffff80001c87
registers:
  rax 0x000000000000000a  rbx 0xffff80003fe24000  rcx 0xffffffff80001ad6
  …
boot stopped: unhandled trap
```

- **x64** (`Hal/X64/TrapTables.S`, `TrapEntry.S`, `X64Trap.cs`): the kernel's own GDT (null, code `0x08`, data `0x10`, TSS `0x18`), a TSS with IST1 for #DF, IST2 for NMI and IST3 for #MC (16 KiB each), and interrupt gates for vectors 0–31. Limine's GDT is in reclaimable memory and its IDT is undefined. Each stub pushes a 0 where the CPU pushes no error code, then the vector; the common path saves the general registers and CR2, then the FP/SIMD state below the frame. Until `X64Cpu.EnableFeatures` turns XSAVE on, that is FXSAVE (512 bytes, 16-byte aligned; the entry stub sets `CR4.OSFXSR`). From then on it is XSAVE of every component in XCR0 (x87, SSE and, when present, AVX), in an area of the size CPUID leaf 0xD reports (`dk_x64_use_xsave`), 64-byte aligned, with its 64-byte header zeroed first, because XRSTOR faults on a header whose reserved bytes are not zero. A #PF is decoded from CR2 and the error code.
- **arm64** (`Hal/Arm64/TrapVectors.S`, `Arm64Trap.cs`): a 16-entry `VBAR_EL1` table whose entries save x0–x30, sp, `ELR`, `SPSR`, `ESR`, `FAR`, q0–q31, `FPCR` and `FPSR` (an 832-byte `Arm64TrapFrame`). On return it restores `ELR` and `SPSR` from the frame, because a nested trap would have overwritten them. Aborts are decoded from `ESR`'s EC, WnR and fault status, with `FAR` unless FnV is set. Because exceptions always use `SP_ELx`, the entry stub selects it before loading the boot stack (`.learnings/limine-arm64-entry-state.md`). Each entry first checks that its frame would not land in a stack guard ([Threads and context switch](#threads-and-context-switch)).
- **riscv64** (`Hal/RiscV64/TrapEntry.S`, `RiscV64Trap.cs`): one `stvec` entry in direct mode, 4-byte aligned (`.learnings/riscv64-stvec-needs-4-byte-alignment.md`), saving x1–x31, `sepc`, `sstatus`, `scause`, `stval`, f0–f31 and `fcsr` on the current stack (a 560-byte `RiscV64TrapFrame`). On return it restores `sepc` and `sstatus` from the frame. Misaligned, access and page faults are memory faults, with the access from the cause and the address from `stval`. RISC-V reports a missing page and a forbidden access with the same cause, so for page faults `Hal/RiscV64/SvPageTable.cs` (host-tested) walks the live Sv39/Sv48/Sv57 tables through the direct map: a valid leaf means permission denied, none means not mapped. Registers are listed by ABI name (`ra`, `sp`, … `t6`).

**Test scenarios.** With `dk.test-scenario=<name>` on the command line the kernel faults on purpose after the boot report (`Core/Boot/TestScenario.cs`). The names are listed once, in `build/lib/image.sh`: `page-fault` reads address `0x8`, `write-code` writes to a kernel function, `execute-data` calls into the boot stack, `invalid-instruction` runs `ud2`, `udf #0` or `unimp`, and `fail-fast` indexes a string past its end. A scenario that returns stops with `test scenario did not panic`. `TrapTests` boots the first four on every architecture and expects the decoded trap, a backtrace and exit status 35; `PanicTests` boots `fail-fast`. `fp-trap` is the exception: it returns from its trap and ends with success.

## Limine

| | |
|---|---|
| Version | 12.11.3, pinned in `build/limine.env` |
| Asset | `limine-binary.tar.xz` from the GitHub release |
| SHA-256 | `db529e27919dfac716e59992fedc7930271debc86eb584461ebea59c6ad07b7b` |
| Protocol | base revision 6 |

`build/lib/limine.sh` downloads the archive over HTTPS only (`--proto '=https' --tlsv1.2`) into `.cache/limine/<version>/`, and checks its SHA-256 against the pin on every build, not only after a download, so a cache that changed on disk is also caught. A mismatch stops the build. It then extracts `LICENSE` and the loader of every active architecture (`BOOTX64.EFI`, `BOOTAA64.EFI`, `BOOTRISCV64.EFI`, from `build/lib/arch.sh`) again into a fresh directory, so an edited extracted file cannot survive either.

When the pin was set (2026-12-16) the hash was checked two more ways: it matches the SHA-256 digest GitHub records for the release asset, and the release's detached GPG signature verifies against the Limine maintainer's key (fingerprint `05D2 9860 D0A0 668A AEFB 9D69 1F3C 021B ECA2 3821`, published at `github.com/mintsuki.gpg`). **To change the version:** download the new archive and its `.sig` into an empty directory, check the signature with that key in a throwaway `GNUPGHOME`, compare the hash with GitHub's asset digest, then update `build/limine.env` and this table.

The kernel's requests are in `Hal/Common/LimineRequests.S` and read through the structs in `Hal/Common/Limine/`. They are the base revision tag and the executable command line, firmware type, memory map, executable file, HHDM, device tree blob, RISC-V boot hart ID and RSDP requests. Limine answers the device tree, hart ID and RSDP requests only where they apply. From base revision 4 the RSDP address is an HHDM (virtual) address, not a physical one (`.learnings/limine-rsdp-is-virtual-from-revision-4.md`). If Limine does not support revision 6, the kernel prints a message and halts. The protocol and configuration references are archived under `research/sources/` (see `research/index.md`).

## Disk image

`build/lib/image.sh` builds a 128 MiB raw disk with a GPT and one EFI system partition (sectors 2048 to 260095, FAT32, label `DOTKERNEL`), without mounting anything or needing root:

```
/EFI/BOOT/BOOTX64.EFI       Limine, x64
/EFI/BOOT/BOOTAA64.EFI      Limine, arm64
/EFI/BOOT/BOOTRISCV64.EFI   Limine, riscv64
/EFI/BOOT/LIMINE-LICENSE
/EFI/BOOT/limine.conf       from build/limine.conf.in
/boot/x86-64/kernel.elf
/boot/aarch64/kernel.elf
/boot/riscv64/kernel.elf
```

One image boots on every architecture: each firmware loads its own `BOOT*.EFI`, and the single `limine.conf` entry picks the kernel through Limine's `${ARCH}` macro. `out/disk.img` has an empty kernel command line. `out/disk-test.img` passes `dk.test-exit`, which makes the kernel end QEMU with the success status after the boot report, for the integration tests. Each `out/disk-test-<scenario>.img` adds `dk.test-scenario=<scenario>` (see [Traps](#traps)).

## Running under QEMU

`build/run.sh` builds this command line (shown for `--test`):

| | x64 | arm64 | riscv64 |
|---|---|---|---|
| Machine | `-machine q35 -cpu max` | `-machine virt,gic-version=3 -cpu cortex-a72` | `-machine virt,acpi=off -cpu rv64 -bios default` |
| Common | `-m 1G -serial stdio -display none -no-reboot` | the same | the same |
| Firmware | `-drive if=pflash,format=raw,readonly=on,file=<code>` and `-drive if=pflash,format=raw,file=<per-run copy of vars>` | the same | the same, after OpenSBI |
| Disk | `-drive format=raw,file=out/disk-test.img,snapshot=on` | the same | the same |
| Test exit | `-device isa-debug-exit,iobase=0xf4,iosize=0x04` | `-semihosting` | `-semihosting` |
| Display | none | `-device ramfb` | `-device ramfb` |

- **CPU.** x64 needs `-cpu max` (or a model with x86-64-v2) for ILC's baseline (plan §4). arm64 uses `cortex-a72`, an ARMv8.0-A core matching ILC's `armv8-a` baseline. Ubuntu's AAVMF 2025.11 faults during its own startup under QEMU 10.2's `-cpu max` (`.learnings/aavmf-faults-under-cpu-max.md`). riscv64 uses `rv64`, QEMU's RV64GC core with common extensions, with OpenSBI in M-mode (`-bios default`) and edk2 above it. `acpi=off` because, with ACPI tables, Ubuntu's edk2 2025.11 gives the boot loader no device tree, which the riscv64 kernel needs (`.learnings/qemu-riscv64-virt-under-edk2.md`).
- **Firmware.** `run.sh` takes the firmware from `DK_FIRMWARE_CODE` and `DK_FIRMWARE_VARS` (and optionally `DK_FIRMWARE_FORMAT`) when both are set. Otherwise `build/tools/FindFirmware.cs` (compiled by `build.sh`, run with `--no-build` so that concurrent runs never compile it together: `.learnings/file-based-app-concurrent-first-build.md`) reads QEMU's firmware descriptors (the `-L help` data directories, `/etc/qemu/firmware` and `$XDG_CONFIG_HOME/qemu/firmware`) and picks a UEFI build without Secure Boot, enrolled keys or SMM for the architecture and machine type. Each run gets its own copy of the variable store under `out/<arch>/`, deleted when `run.sh` exits; a run killed with `SIGKILL` leaves its copy behind, which is safe to delete.
- **Disk.** `snapshot=on` sends writes to a temporary overlay, so the image is never changed and concurrent runs can share it.
- **Exit status.** The test image ends QEMU with status 33 when boot succeeds and 35 when the kernel stops it (`boot stopped: …`), on every architecture: x64 writes `0x10` or `0x11` to port `0xF4` (`isa-debug-exit` gives `(value << 1) | 1`), and arm64 and riscv64 make the semihosting `SYS_EXIT` call with `{ADP_Stopped_ApplicationExit, 33 or 35}` (`hlt #0xf000`; on riscv64 the uncompressed `slli`/`ebreak`/`srai` sequence, which QEMU honours in S-mode). `run.sh` passes QEMU's status through. Without `dk.test-exit` the kernel halts and QEMU keeps running.
- **Other CPU models.** Arguments after `--` go to QEMU after `run.sh`'s own, and QEMU keeps the last `-cpu`, so `run.sh --arch x64 --test -- -cpu EPYC-v4` boots on that model. `CpuModelTests` does this for `EPYC-v4` (AMD), `Skylake-Client-v4` (Intel), `cortex-a76` (arm64 with PAN), `rv64,v=true` and `rv64,zicond=true` (riscv64 extensions read from the device tree) and `qemu64`, which lacks x86-64-v2 and must be refused. No riscv64 model is refused: a CPU without C or D could not run Limine or the kernel's first instructions, so the baseline check never runs on one.
- **Signals.** QEMU runs as a child of `run.sh`; `INT`, `TERM` and `HUP` are forwarded to it.

## Source-level debugging

`build/debug.sh --arch <arch>` starts QEMU paused (`-S`) with the gdbstub on `127.0.0.1` only. QEMU's `-s` shorthand would listen on every network interface and give anyone who can reach the port full control of the guest. It logs interrupts to `out/<arch>/qemu.log` (`-d int`), and attaches `gdb-multiarch` (or `gdb` when the host matches the target) to `out/<arch>/kernel.elf`. ILC's `-g` DWARF gives C# file and line information:

```
(gdb) break KernelMain.cs:48
(gdb) continue
Breakpoint 1, Run (requests=0xffffffff80006020 <dk_limine_requests>, layout=0xffffffff80004260 <dk_image_layout>) at …/src/Kernel/Core/KernelMain.cs:48
48	            KernelLog.WriteLine("Hello from C#");
(gdb) next
50	            CpuReport.Write();
```

`GdbSourceSteppingTests` checks this on every architecture: a breakpoint on the greeting line is hit, and `next` stops on a later line of the same file.

## Panics

A panic (`Core/Debug/Panic.cs`) prints the reason, for a trap the decoded trap and the registers (see [Traps](#traps)), then a backtrace named from the kernel's own symbols, and stops with `boot stopped: <reason>` (exit status 35 in test mode). The trap dispatcher panics with `unhandled trap`; `RhpFallbackFailFast`, which every failed bounds check and corlib fail-fast reaches, panics with `fail-fast`.

```
panic: unhandled trap
trap: memory fault
  cause: #PF page fault (vector 0x0e)
  access: read of 0x0000000000000008, not mapped
  pc: 0xffffffff80003e13
registers:
  …
backtrace:
  #0 0xffffffff80003e13 DotKernel_Kernel_DotKernel_Core_Boot_TestScenario__RunIfRequested+0x173
  #1 0xffffffff800028aa DotKernel_Kernel_DotKernel_Core_KernelMain__Run+0x12a
  #2 0xffffffff80000122 _start+0x36
boot stopped: unhandled trap
```

- **Symbols.** Limine's Executable File request gives the kernel its own ELF file. `Core/Debug/ElfSymbolTable.cs` finds the first sized `FUNC` symbol that holds an address; ILC's mangled names come before their export aliases (`kmain`), so frames carry the namespace, type and method. Return addresses are looked up through the byte before them. If the table cannot be read, boot prints `kernel symbols: unavailable` and frames show `?`.
- **x64 unwinds with DWARF CFI** from the loaded `.eh_frame` (`Hal/Common/Dwarf/`, `X64Trap.Backtrace`), because RyuJIT gives most functions no frame pointer. The assembly routines in `Hal/X64/Cpu.S` carry `.cfi_*` directives, and `_start` marks its return address undefined, which ends the walk. A trap whose pc has no FDE (a jump to data or through a bad pointer) is taken as just called, with its return address at `[rsp]`.
- **arm64 walks frame records** from x29 (`Arm64Trap.Backtrace`). A trap whose pc is outside `.text` takes x30 as the next frame. Assembly routines that can trap (MMIO, `udf`) build a frame record. A frameless leaf function builds none, so its caller is missing from the backtrace; x30 is in the register dump.
- **riscv64 walks frame records** from s0 (`RiscV64Trap.Backtrace`) the same way, with `ra` for a pc outside `.text`. RyuJIT's riscv64 record has arm64's shape, `[s0]` the caller's s0 and `[s0 + 8]` the return address, only 8-byte aligned, not the usual RISC-V layout with `ra` below s0 (`.learnings/ryujit-riscv64-frame-record.md`). `dk_invalid_instruction` builds one.
- **Every stack read is checked:** 8-byte aligned (16 for an arm64 record, 8 for a riscv64 one), inside the stack the walk starts on, and each frame above the last, so a corrupt stack ends the walk instead of faulting. The walk stops at 32 frames. Which stack that is, the boot stack, the emergency stack or a thread's, the HAL asks the kernel through the `KernelStacks.Containing` pointer it is given at `IHalTrap.Initialise`.
- **Frames that are not on the stack do not appear.** ILC turns a call in tail position into a jump: `RhpFallbackFailFast` jumps to `Panic.Now`, and the throw helpers are inlined into the code that checks, so a fail-fast backtrace reads `Panic__Now`, then the failing check (`String__get_Item`), then its callers.
- **No allocation, no stack buffers:** the unwinder's scratch space is in static storage, since the panic may be reporting a corrupt or exhausted stack, and a stack buffer would put a cookie check in the unwinder's own frames. A panic during a panic stops at once with `boot stopped: panic while panicking: <reason>`.

**Host tests.** The ELF and DWARF code has no hardware dependency, so `tests/Host` compiles the same files against the real BCL (plan §5) and tests them with synthetic input: malformed ELF headers and tables, LEB128 and pointer encodings, `.eh_frame` records (`zR`, `zLR`, 64-bit lengths, terminators, bad CIE pointers), CFA programs (advances, remember/restore, expressions rejected) and a synthetic three-frame stack. Pure code uses only what both corlibs provide; the kernel's has no `MaxValue` constants, for one.

## Physical memory

`Core/Mm/FrameAllocator.cs` hands out 4 KiB physical frames from Limine's memory map (plan M2; a bitmap, decided in plan §21). `Core/Mm/PhysicalMemory.cs` holds the kernel's one instance, set up right after the memory map report, and prints:

```
frames: 249664 free of 249664 (975 MiB), 42 MiB reclaimable later
```

- **The bitmap** has one bit per frame from frame 0 to the highest usable or bootloader-reclaimable frame (1 = in use; 32 KiB per GiB). It sits at the start of the first usable entry large enough for it, reached through the direct map, and its own frames are marked used. A next-free hint makes single allocations cheap; contiguous, aligned runs (`AllocateContiguous`) are found by scanning (`Core/Mm/FrameBitmap.cs`).
- **Frame 0 is never handed out**, and the allocator's own tables are never put there, so a zero `PhysAddr` can mean "none". x64's memory map under OVMF does list it as usable (`.learnings/limine-frame-zero-can-be-usable.md`).
- **Every frame has one owner** (plan P4; `Core/Mm/FrameOwner.cs`), kept in a table of 4 bytes per frame right after the bitmap:
  - `Reserved`: not RAM the allocator manages, such as firmware regions, the kernel image, holes, frame 0, and reclaimable memory until it is reclaimed;
  - `Free`;
  - `Kernel`: everything the kernel takes, its own tables included;
  - `Process` and `Device`: encoded, but unused until M6 and M9.

  A free must name the owner: freeing a `Reserved` frame (`NotManaged`) or one someone else holds (`NotOwner`) is refused and changes nothing. A frame's bitmap bit is clear exactly when its owner is `Free`.
- **Free frames are zero.** Free memory is zeroed once after start-up, reclaimed ranges before they are freed, and every frame on its way back to the allocator. A frame handed out is therefore always zero, and no data outlives its owner (P4). The heap and page tables no longer zero fresh frames themselves. The owner is checked before a frame is zeroed, so a refused free never wipes memory that is not the caller's. Zeroing 1 GiB at start-up costs about 0.3 s under QEMU.
- **The memory map is checked, not trusted.** A usable or reclaimable entry that is not page-aligned, wraps, or overlaps any other entry is skipped, and the boot log counts it. Limine promises none of that happens.
- **Bootloader-reclaimable memory** holds Limine's page tables, its responses and the device tree, so it stays in use until `ReclaimBootloaderMemory`, which runs once the kernel is on its own page tables (M2 #13). Up to 64 such ranges are recorded; any beyond stay in use and are counted.
- **Misuse panics:** running out (`Allocate`), freeing a frame twice, freeing a frame that is not managed RAM or that the kernel does not own, or an address that is not a frame. The `Try` variants return false instead.
- **Ownership test:** `dk.test-scenario=ownership` (`Core/Boot/OwnershipScenarios.cs`) checks that an allocated frame is the kernel's and a freed one is `Free`, and that the same frame comes back zeroed. It also checks that the kernel image's frames are `Reserved`, and that `Map` refuses write+execute. `free-reserved` frees a kernel image frame and must panic. `OwnershipTests` runs both on every architecture.
- **Stress test:** `dk.test-scenario=frame-stress` (`Core/Boot/FrameStress.cs`) takes every free frame, chaining them through their own first quadword, checks that one more allocation fails, frees them all, takes and frees an aligned 2 MiB run, and checks the free count after each step. `FrameStressTests` runs it on every architecture: about 250,000 frames, in 2 s on x64 and 6–7 s on arm64 and riscv64 under QEMU.

**Host tests.** `FrameBitmapTests` and `FrameAllocatorTests` compile `Core/Mm/` with the Limine memory-map structs and run it over synthetic maps, with a buffer standing in for physical memory.

## Page tables

From early boot the kernel runs on its own page tables, not Limine's (`Core/Mm/KernelAddressSpace.cs`, plan M2):

```
page tables: x86-64 4-level, kernel image 45 pages, direct map 1023 MiB in 0 1 GiB + 510 2 MiB + 800 4 KiB pages
frames: 260495 free of 260503 (1017 MiB), 0 bytes reclaimable later
```

- **W^X in `Map`.** No mapping is ever both writable and executable: `PageTableEditor.Map` returns `MapResult.WriteAndExecute` for any such request, whatever the address or format (plan P1). The kernel's own mappings never ask.
- **One walker, three formats.** `Hal/Common/Paging/PageTableEditor.cs` maps, unmaps and translates through the direct map for any `IPageTableFormat`: x64 4-level (`Hal/X64/X64PageTableFormat.cs`), arm64 VMSAv8-64 with a 4 KiB granule and 4 levels for TTBR1 (`Hal/Arm64/Arm64PageTableFormat.cs`), and riscv64 Sv39 and Sv48 (`Hal/RiscV64/SvPageTableFormat.cs`). Every format has 512 entries per table and 9 index bits per level, so only the entry encoding differs. A mapping never replaces another and a large page in the way is refused, not split. `Unmap` frees each table it leaves empty, and a `Map` that runs out of table frames frees what it built. `PageTableEditorTests` runs every case on all four formats and checks each format's bits.
- **`IHalMmu`** (`Hal/X64/X64Mmu.cs`, `Hal/Arm64/Arm64Mmu.cs`, `Hal/RiscV64/RiscV64Mmu.cs`) wraps the walker with the root register and the TLB. It keeps the paging mode Limine chose, and refuses one it does not handle: arm64 checks for a 4 KiB granule and T1SZ = 16, and riscv64 takes Sv48 or Sv39 from `satp`. Table frames come from the frame allocator through two managed function pointers (`PageTableMemory`), so the HAL does not depend on the core. 1 GiB pages on x64 need CPUID `0x80000001` EDX bit 26.
- **The kernel's tables** map the image per section, read+execute, read-only and read+write, each page at the frame Limine loaded it into (found by translating through Limine's tables). They also map the direct map at Limine's offset: usable, bootloader-reclaimable, ACPI-reclaimable, ACPI-NVS and reserved-mapped memory, rounded out to pages and merged, read+write and **never executable**. Executable-and-modules memory (the loaded kernel image, and boot modules later) is mapped in a second pass, **read-only** and never executable: a writable alias of the image's pages would let kernel code be changed and then run through the image mapping (#112). If a writable range shared a page with the image, that pass would find the page mapped already and boot would stop. `dk.test-scenario=write-code-alias` reads a kernel function's first byte through the direct map and then writes it, which must fault with `permission denied` (`OwnershipTests`). Limine's own direct map is read-write-execute (`.learnings/limine-direct-map-is-executable.md`). The framebuffer is mapped separately, write-combining (see [Cache modes](#cache-modes)). The largest pages the alignment allows are used: under QEMU the reserved holes and the framebuffer leave no whole aligned GiB of RAM, so the direct map is mostly 2 MiB pages (`.learnings/qemu-memory-maps-leave-no-gigabyte-pages.md`). arm64's TTBR0 keeps the entry stub's UART mapping.
- **The switch** (`Activate`) drops every TLB entry of the CPU, global ones included: x64 reloads CR3 and toggles `CR4.PGE`; arm64 writes TTBR1 and runs `tlbi vmalle1` (`alle2` at EL2); riscv64 writes `satp` between two `sfence.vma`.
- **Then Limine's memory is reclaimed.** Nothing reads it any more: the command line is copied into the kernel when boot starts (`Core/CommandLine.cs`, up to 1024 bytes, with a warning if cut), and everything else Limine reported was read earlier. The second `frames:` line counts it: 25–42 MiB more under QEMU.
- **Stress test.** `dk.test-scenario=map-stress` (`Core/Boot/MapStress.cs`) maps 4096 fresh frames as 4 KiB pages and one 2 MiB page at `0xFFFF_FFFF_0000_0000` (a scratch range valid in every format). It checks each mapping by writing through it and reading through the direct map, unmaps everything with `InvalidateLocal`, frees the frames, and checks that the free count is back where it started, page tables included. `MapStressTests` runs it on every architecture.

### Cache modes

`PageFlags` carries a cache mode (plan §3.1): `CacheWriteBack` (RAM, the default), `CacheWriteCombining` (framebuffers), `CacheUncached`, and `CacheDevice` (registers, never executable). Each format encodes it, and the kernel programs the tables those encodings index before it switches to its own page tables (`HalMmu.Initialise`):

| | x64 | arm64 | riscv64 |
|---|---|---|---|
| Programmed | `IA32_PAT` = WB, WT, UC-, UC, WP, WC, UC-, UC (entries 0–5 as Limine left them), read back to check | `MAIR_EL1` = Attr0 `0xFF` Normal WB, Attr1 `0x44` Normal non-cacheable, Attr2 `0x00` Device-nGnRnE (the entry stub's PL011 mapping keeps its meaning), read back to check | nothing; Svpbmt is a per-page field |
| WriteBack | PAT index 0 | AttrIndx 0 | PBMT 0 (PMA) |
| WriteCombining | index 5 (PAT bit + PWT) | AttrIndx 1 | PBMT 1 (NC) |
| Uncached | index 3 (PCD + PWT) | AttrIndx 1 | PBMT 1 (NC) |
| Device | index 3; decodes as Device | AttrIndx 2, plus PXN and UXN | PBMT 2 (IO), never X |

- **x64's PAT bit** is bit 7 in a 4 KiB leaf and bit 12 in a large leaf, where bit 7 is the page-size bit, so decoding needs the level (`.learnings/x64-pat-bit-moves-with-page-size.md`). Without PAT (CPUID 1 EDX bit 16) write-combining falls back to UC.
- **riscv64 without Svpbmt** has no per-page cache modes: PBMT is reserved and stays 0, every mode encodes as PMA and decodes as write-back, and the platform's physical memory attributes decide. QEMU's default `rv64` lacks Svpbmt; `-cpu rv64,svpbmt=true` has it. The device tree reports it, and `RiscV64Mmu` uses it only then (plan §17.3).
- **The framebuffer** joins the direct map write-combining, at its direct-map address so Limine's framebuffer pointer stays valid. The boot report says `framebuffer <size> write-combining`. Limine trims other entries off framebuffer pages; a page that is mapped already anyway keeps that mapping and is counted.
- **Device registers** go into a window at `0xFFFF_FFFF_E000_0000` (256 MiB): `KernelAddressSpace.MapDevice(PhysAddr, bytes)` maps whole pages as Device, read+write, never executable, and panics when the window is full. Nothing unmaps them yet; the first caller beyond the tests comes with drivers (M9).
- **Test:** `dk.test-scenario=cache-modes` (`Core/Boot/CacheModes.cs`) prints the decoded mode of the framebuffer's first page and of a device mapping. It reads a register with a known value through the device mapping: the HPET capabilities (vendor `0x8086`) on x64, the PL011's PeriphID0 (`0x11`) on arm64, and the NS16550A's line status (`0x60` when idle) on riscv64, at QEMU's fixed addresses (`Hal/<Arch>/QemuTestRegister.cs`, test-only). `CacheModeTests` runs it on all three architectures and on riscv64 with Svpbmt.

## Kernel heap

Every `new` in the kernel goes to `Core/Mm/KernelHeap.cs`, through the allocation helpers ILC calls (`Core/Rt/Allocation.cs`: `RhpNewFast`, `RhpNewArrayFast`, `RhpNewPtrArrayFast`). There is no GC (plan D4): `Kernel.Free(obj)` gives an object back. Freeing one larger than a slot waits for every CPU to drop its pages, so it panics when interrupts are masked, as they are under a spinlock (#158).

```
heap: ready, large-object window 4 GiB
```

- **Object layout** (`Core/Rt/MethodTable.cs`, from `dotnet/runtime` v11.0.1, linked in `research/index.md`): an object reference points at its `MethodTable` pointer, and the 8-byte object header sits just before it. The `MethodTable`'s base size (offset 4) counts that header, so a block of `BaseSize` bytes holds the object at block + 8. An array also needs length × component size (the low 16 bits of the flags word, when bit 31 is set), rounded up to 8, and stores its 32-bit length after the `MethodTable` pointer. The helpers set both; the rest of the block is zero.
- **Slabs, up to 2 KiB** (plan §21): each class has its own cache, keyed by its `MethodTable` address, so a freed object's memory is only reused for the same type. Arrays share size-class caches of 16, 32, … 2048 bytes. A slab is one 4 KiB frame from the frame allocator, reached through the direct map. It holds an 80-byte header (magic, cache key, slot size, free list, partial-list links, a used bitmap), then its slots (`Core/Mm/SlabPage.cs`). A slab that fills leaves its cache's partial list, and one that empties goes straight back to the frame allocator. Caches live in an open-addressing table that doubles when half full (`Core/Mm/SlabDirectory.cs`); slabs name their cache by key, so entries may move. The 2048-byte class fits one slot per page, because the header takes the rest.
- **Large objects, over 2 KiB**, get pages of their own in a 4 GiB window at `0xFFFF_FFFE_0000_0000`, each object followed by an unmapped guard page. A write past the end faults instead of corrupting a neighbour. The window's pages are tracked by a `FrameBitmap`; each mapped page is a separate, zeroed frame. A 16-byte header (magic, page count) starts the first page.
- **Zeroing:** a slot is zeroed when it is given back and pages are zeroed when taken, so an allocation is always zero. Freed large-object frames are zeroed before they go back.
- **Misuse panics:**
  - an allocation before `KernelHeap.Initialise`;
  - a negative or oversized array length;
  - running out of memory (`new` never returns null, plan §21);
  - freeing an object twice, an address inside an object, or anything the heap does not hold.

  A slab that emptied is gone, so freeing an object a second time after its slab emptied reports `never allocated, or freed already`.
- **Not yet:** storing a reference into a heap object or an `object[]` needs the write barriers and `StelemRef`, and `new string` needs `String.Ctor`. These arrive in M3. Until then, kernel objects hold value types, and the tests keep objects by address. A failable allocation path arrives with its first caller, quota checks in M7: `new` cannot return null soundly, because RyuJIT treats its result as never null (`.learnings/ryujit-new-is-never-null.md`).
- **Tests.** `MethodTableTests`, `SlabPageTests` and `SlabDirectoryTests` (host) cover the sizes, the slots, double frees and the directory's growth. `HeapTests` boots three scenarios on every architecture:
  - `heap-stress` allocates about 10,000 objects of three classes, arrays in every size class and 64 large arrays, checks them all, frees them in a mixed order, and checks that no slab or large page and no frame is left;
  - `heap-overrun` writes to a large array's guard page, which faults (`write of 0x…, not mapped`);
  - `heap-double-free` frees an object twice (`panic: object freed twice`).

### Allocation sites (DK0001)

`tools/Analyzers` (plan §5) is a Roslyn analyzer the kernel project loads (`ProjectReference` with `OutputItemType="Analyzer"`), so its rules fail the kernel's own build. **DK0001** (error) reports any expression that allocates on the kernel heap outside a method, constructor, property or type marked `[KernelAllocates]` (`Core/KernelAllocatesAttribute.cs`, plan §21). It reports:
- `new` of a class (`new T()` too, unless `T` is a struct);
- an anonymous object;
- an array, including an implicit `params` array;
- boxing;
- a delegate (lambdas and method groups);
- non-constant string concatenation and interpolation;
- a collection expression.

Struct `new`, `stackalloc`, constant strings and function pointers (`&Method`) are not allocations, and neither are attribute arguments: Roslyn shows them as object creations, but they are metadata (`.learnings/roslyn-attribute-arguments-are-object-creations.md`). The analyzer is built against Microsoft.CodeAnalysis.CSharp 5.12.0, the compiler SDK 11.0.101 ships (`tools/Directory.Packages.props`), because an analyzer must not need a newer compiler than the one that loads it. `tests/Analyzers` compiles snippets with it and checks each case, approved and not.

### Kernel language subset (DK0002–DK0005)

The same assembly's `KernelLanguageAnalyzer` rejects, as errors, the C# the kernel's runtime does not support (plan M3 and §21, "Kernel language subset"):

| Rule | Reported | Why |
|---|---|---|
| **DK0002** | A field marked `[ThreadStatic]`. | The thread pointer (FS, `TPIDR_EL0`, `tp`) belongs to user mode, and `common.ld` discards TLS sections. Keep per-thread state in the thread object (M5). |
| **DK0003** | A generic virtual method: a generic method that is `virtual`, `abstract` or `override`, or an instance generic method declared in an interface. Static generic interface members are resolved at compile time and are allowed. | Dispatching one needs ILC's generic virtual method tables and most of NativeAOT's type loader; `RhpDispatchResolve` panics on such a cell. |
| **DK0004** | An `in` or `out` type parameter on an interface or delegate. | The kernel's casts and interface dispatch are exact; where only variance could decide they panic. |
| **DK0005** | A `catch` clause. `try`/`finally` and `using` are allowed. | `throw` is a panic, so a catch would never run (plan §20). |

The analyzer runs on the kernel project only: the corlib and the runtime helper probe are not checked (the probe keeps its `[ThreadStatic]` use to record what ILC demands). `tests/Analyzers` checks each rule and the supported neighbours of each.

### Statics

No static constructor runs at run time in the kernel (plan §21): one run lazily on first access could race on another CPU, run in interrupt context, or allocate before the heap exists. Every kernel static must therefore be one ILC preinitialises at compile time: a constant, a literal, a `default`, or an initialiser ILC's interpreter can evaluate from other preinitialised values (it does not run code that reads run-time state, such as hardware or another type's statics it could not preinitialise). Set run-time state in an explicit `Initialise` method called from `kmain` in a known order instead.

ILC leaves a `<Type>___cctor` function in the image for each type whose static constructor it could not run at compile time. `StaticConstructorTests` reads each architecture's `kernel.elf` symbol table and fails, naming the types, if there is any. The class-constructor runner stays implemented (see [Managed helpers](#managed-helpers)) for the user runtime; while the `runtime` scenario still had one such type (`LazyStatics`) during #17, it ran correctly on all three architectures.

Reference-type statics that ILC cannot preinitialise but that need no constructor, such as the C# compiler's cache of a method-group delegate, are different: they need a GC static base, which [run-time start-up](#run-time-start-up) makes before any other kernel code runs.

## Runtime helpers

ILC demands two kinds of helper from the code it compiles:

- **Native symbols.** ILC leaves these undefined in the object, and the link must resolve them. The kernel defines them: the ones with their own register contracts in `Hal/<Arch>/RuntimeStubs.S` and `Hal/Common/StackCookie.S`, the rest as C# `[RuntimeExport]` methods in `Kernel/Core/Rt` (plan §5, M3 #17).
- **Managed helpers.** ILC finds these by namespace, type and name in the system module, `DotKernel.Corlib`. If one is missing, ILC stops with `Expected type|method|field '…' not found`. Those that need the kernel (allocation, `MethodTable` walks) forward to it through `[RuntimeImport]`, so their logic lives in `Core/Rt`, where the pure parts are host-tested.

`tests/RuntimeHelperProbe` records both. It has one `[UnmanagedCallersOnly]` export per language feature, is compiled with the kernel's ILC flags, and is never linked. Its factories are `NoInlining`, and its interface has five unrelated implementers, so that ILC cannot devirtualise the calls being probed. `build/ilc-native-symbols/x64.txt`, `arm64.txt` and `riscv64.txt` list each probe object's undefined symbols, which include the corlib's own `Dk*` imports that the probe reaches. `RequiredSymbolsTests` fails, naming each extra or missing symbol, when an ILC change alters either list.

**Where `throw` would go, the kernel panics** (plan §20): a failed cast, a mismatched array store, an unbox of the wrong type and `throw` itself each stop boot, naming the types involved by their `_ZTV…` symbols (`Panic.WithTypes`).

### Native symbols

| Symbol | x64 | arm64 | riscv64 | Demanded by | Kernel definition |
|---|---|---|---|---|---|
| `RhpReversePInvoke`, `RhpReversePInvokeReturn` | yes | yes | yes | Every `[UnmanagedCallersOnly]` method, on entry and exit, and the module initialiser ILC generates. | `Core/Rt/ReversePInvoke.cs`: nothing to do, the kernel has one mode. |
| `RhpNewFast`, `RhpNewArrayFast`, `RhpNewPtrArrayFast` | yes | yes | yes | Allocating an object (`new`, boxing, a delegate, an exception) or an array. | `Core/Rt/Allocation.cs` ([Kernel heap](#kernel-heap)). |
| `RhpAssignRef` | yes | | | GC write barrier: a reference stored into a heap object or a static. | `RuntimeStubs.S`: the store, `rdi` = location, `rsi` = reference. |
| `RhpCheckedAssignRef` | yes | | yes | The same for a store through a `ref`, which may not point into the heap. | x64 as above; riscv64 `fence rw,rw` then `sd t4, 0(t3)`. |
| `RhpAssignRefArm64`, `RhpCheckedAssignRefArm64` | | yes | | Both barriers, under their arm64 names: location in `x14` (preserved), reference in `x15`; only `x12` and `x17` may be trashed. | `stlr x15, [x14]`. |
| `RhpAssignRefRiscV64` | | | yes | The unchecked barrier, under its riscv64 name: location in `t3` (preserved), reference in `t4`; only `t2` and `t6` may be trashed. | `fence rw,rw` then `sd`. |
| `RhpInterfaceDispatch` | yes | yes | yes | An interface call that ILC could not devirtualise. See [Interface dispatch](#interface-dispatch). | `RuntimeStubs.S`, calling `DkResolveInterfaceDispatch` (`Core/Rt/InterfaceDispatch.cs`). |
| `RhpDispatchResolve` | yes | yes | yes | A call to a generic virtual method. | `Core/Rt/InterfaceDispatch.cs`: resolves interface cells and panics on a generic virtual method cell; such methods are not supported (plan §21). |
| `RhpThrowEx` | yes | yes | yes | `throw`. | `Core/Rt/Exceptions.cs`: panic `unhandled exception`, naming the type. |
| `RhpFallbackFailFast` | yes | yes | yes | `FailFast.Now()` in our corlib (`[RuntimeImport]`), and the fail-fast after a stack-buffer cookie mismatch. | `Core/Rt/FailFast.cs`: panic `fail-fast`. |
| `__security_cookie` | yes | yes | yes | A `stackalloc` buffer whose length is not a small constant: RyuJIT stores the cookie above the frame's locals and checks it on return. Fixed-size buffers and small constant `stackalloc`s get no check. | `Hal/Common/StackCookie.S`; see [Stack cookie](#stack-cookie). |
| `DkIsInstanceOf`, `DkCheckCast`, `DkStelemRef`, `DkLdelemaRef`, `DkBox`, `DkUnbox`, `DkUnboxNullable`, `DkUnboxTypeTest`, `DkNewString` | yes | yes | yes | The corlib's casting, boxing and `String.Ctor` helpers, which import them. The probe lists the ones its features reach. | `Core/Rt/CastHelpers.cs` and `Core/Rt/Strings.cs`. |
| `__tls_get_addr` | yes | | | `[ThreadStatic]`, through the general-dynamic TLS model. arm64 uses TLS descriptor relocations against `tls_InlinedThreadStatics` instead, with no named import, and riscv64 uses no ELF TLS at all: every access calls the managed `ThreadStatics.GetThreadStaticBaseForType`. | None: the kernel bans `[ThreadStatic]` (plan M3), and `common.ld` discards `.tdata`. This matters to the user runtime. |
| `dk_inlined_thread_static_base` | yes | yes | | `[ThreadStatic]`'s slow path, the first access on a thread: the corlib's `ThreadStatics.GetInlinedThreadStaticBaseSlow` imports it (#42). | None: the kernel bans `[ThreadStatic]`. The user runtime's `Thread.cs` allocates the thread's storage object. |
| `dk_thread_static_base` | | | yes | `[ThreadStatic]` on riscv64, every access: the corlib's `ThreadStatics.GetThreadStaticBaseForType` imports it (#42). | None, as above; the user runtime keeps a per-thread array of storage objects. |
| `fmod`, `fmodf` | yes | yes | yes | `%` on `double` and on `float`. | None: the link fails if kernel code uses `%` on floating point. The kernel uses no floating point, and the FP state is not saved on traps until M4. |

These features need no native symbol on any of the three architectures: virtual calls, casts to a sealed class, large struct copy and zeroing, generic statics of value type, 64-bit multiply, divide and remainder, float-to-integer conversions and checked arithmetic. Their code is inline, or it calls a managed helper. RyuJIT also probes large frames inline, so the kernel needs no stack-probe helper; a guard page below each kernel stack comes with kernel threads (M5). Nor does ILC demand C's `memset`, `memcpy` or `memmove`: the JIT calls the managed `SpanHelpers`.

### Managed helpers

Always rooted: ILC's IL scanner requires these in every image, whether or not the code uses them (`.learnings/ilc-scanner-roots-managed-helpers.md`).

| Type | Methods | Implementation |
|---|---|---|
| `System.Buffer` | `BulkMoveWithWriteBarrier` | A plain move: the kernel has no GC (plan D4). |
| `System.SpanHelpers` | `Memmove`, `Fill(ref byte, byte, nuint)`, `ClearWithoutReferences` | In the corlib, in words of 8 bytes, each of them aligned (#88): riscv64 need not take others. `Span<T>.CopyTo` and `Clear` use them for everything without references. `SpanHelpersTests` (host) compares them with a loop over bytes at every place in a word, overlapping too. |
| `System.Runtime.TypeCast` | `CheckCastAny`, `CheckCastInterface`, `CheckCastClass`, `CheckCastClassSpecial`, `IsInstanceOfAny`, `IsInstanceOfInterface`, `IsInstanceOfClass`, `IsInstanceOfException` | `DkCheckCast` and `DkIsInstanceOf`, over `Core/Rt/Casting.cs`. |

Required by a feature: ILC stops if the code uses the feature and the member is missing.

| Feature | Type | Members | Implementation |
|---|---|---|---|
| Arrays | `System.Array<T>` | The type: the base of every `T[]`. | |
| Covariant array store | `System.Runtime.TypeCast` | `StelemRef`; `LdelemaRef`, for `ref` to an element of a reference array. | `DkStelemRef` checks the bounds and the element type, then stores through the checked barrier; `DkLdelemaRef` requires the exact element type. |
| Boxing and unboxing | `System.Runtime.RuntimeExports` | `RhBox`, `RhUnbox2`, `RhUnboxNullable`, `RhUnboxTypeTest` | An enum unboxes to and from its underlying type; a `Nullable<T>` boxes to its value or null. |
| `Nullable<T>` | `System.Nullable<T>` | The runtime's field names, `hasValue` and `value`: ILC reads `value` by name (`.learnings/ilc-needs-runtime-nullable-field-names.md`). | |
| Casts, delegates | `System.Type`, `System.RuntimeType` | The types. | |
| Delegates | `System.Delegate` | The runtime's fields, with its names and order: `_helperObject`, `_target`, `_methodPtr`, `_extraFunctionPointerOrData`. ILC's generated constructors and `Invoke` stubs read them by name. `InitializeClosedInstance`, `InitializeClosedInstanceSlow`, `InitializeOpenStaticThunk` and `InitializeClosedStaticThunk`. | They set the fields as `Delegate.cs` does; a null target or a fat function pointer fails fast. Delegates to generic virtual or interface methods would need `InitializeClosedInstanceWithGVMResolution` and `InitializeClosedInstanceToInterface`, which do not exist. |
| Checked float-to-integer conversion | `System.Math` | `ConvertToInt32Checked`, `ConvertToUInt32Checked`, `ConvertToInt64Checked`, `ConvertToUInt64Checked` | Fail fast: the kernel uses no floating point; the user runtime (M8) brings the range checks. |
| Checked arithmetic | `Internal.Runtime.CompilerHelpers.ThrowHelpers` | `ThrowOverflowException` | Fails fast. |
| 64-bit divide (arm64 only: x64 relies on the CPU's divide fault) | `Internal.Runtime.CompilerHelpers.ThrowHelpers` | `ThrowDivideByZeroException` | Fails fast. |
| A static constructor ILC cannot run at compile time | `System.Runtime.CompilerServices.ClassConstructorRunner` | `CheckStaticClassConstructionReturnGCStaticBase`, `…NonGCStaticBase`, `…ThreadStaticBase` | Runs the constructor once, clearing its context first so recursive access proceeds as in .NET, without a lock. The kernel runs no static constructor at run time (see [Statics](#statics)); the thread-static form fails fast. |
| `[ThreadStatic]` | `Internal.Runtime.ThreadStatics` | `GetThreadStaticBaseForType`, `GetInlinedThreadStaticBaseSlow` | Fail fast: banned in the kernel. |
| `new string(c, count)` | `System.String` | A static `Ctor` with the same parameters as the constructor, which ILC calls in place of the constructor. It must have a body: ILC calls it as an ordinary method, so an `extern` `Ctor` is left undefined. | `Ctor` calls `DkNewString`, which allocates through the array helper with `string`'s `MethodTable`. |
| Default interface methods | `System.Runtime.CompilerServices.RuntimeFeature` | `DefaultImplementationsOfInterfaces` | The C# compiler requires the constant; dispatch reads the default entries. |

When ILC cannot compile a method because a type, member or assembly is missing, it gives the method a body that calls one of nine `ThrowHelpers` methods: `ThrowTypeLoadException`, `ThrowTypeLoadExceptionWithArgument`, `ThrowMissingMethodException`, `ThrowMissingFieldException`, `ThrowFileNotFoundException`, `ThrowInvalidProgramException`, `ThrowInvalidProgramExceptionWithArgument`, `ThrowBadImageFormatException` and `ThrowMarshalDirectiveException`. It then still fails the build, with `error IL1005` naming the missing type. Our corlib defines all nine. Without them the build also fails, but the error names only the missing helper and hides the cause (`.learnings/ilc-throw-helpers-name-load-failures.md`).

### Run-time start-up

NativeAOT's runtime prepares each module before managed code runs (`StartupCodeHelpers.InitializeModules`). The kernel does the part it needs in `Core/Rt/RuntimeStartup.cs`, first thing in `kmain`, from ILC's module header `__ReadyToRunHeader` (its address is in `ImageLayout`):

- **The header** (`Core/Rt/ReadyToRunHeader.cs`): signature `RTR`, version 26, then 16-byte rows `{ int32 section, int32 length, pointer start }`. Another major version or row size stops boot, because its rows might mean something else.
- **GC static bases** (section 201, `Core/Rt/GcStaticRegion.cs`): an array of relative pointers to 8-byte cells. A cell with bit 0 set holds the `MethodTable` of a type's statics object, still to be made; with bit 1 also, a relative pointer to its initial contents. The kernel makes each object, copies the contents in, and stores its address over the cell, which code then reads as the type's GC static base. A class needs one when it has a reference-type static that ILC could not preinitialise, such as the C# compiler's cache of a method-group delegate. The objects come from a 16 KiB arena in the image, not the heap, so no code ever sees an unprocessed cell; they are never freed.
- **Interface dispatch tables** (sections 209, 210, 215 and 331); see below.
- **Refused:** eager class constructors (205), dehydrated data (207) and module initialisers (213). ILC emits none for the kernel; if a later version does, boot stops instead of skipping work the image needs.

### Interface dispatch

.NET 11 changed how interface calls reach the runtime.

- **ILC 7** (MOOS pins `7.0.0-alpha.1.22074.1`): each call site calls indirectly through its dispatch cell. ILC fills each cell with a pointer to `RhpInitialDynamicInterfaceDispatch`, and the runtime rewrites the cell after the first call (`https://github.com/dotnet/runtime/blob/v7.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/InterfaceDispatchCellNode.cs`).
- **ILC 11**: each call site passes `this` in the first argument register and the address of its 16-byte cell `{ MethodTable, target }` in `r11`, `x11` or `t5`, and calls `RhpInterfaceDispatch` directly. The cells are zero-filled `.bss` in section 210.

**How the kernel resolves a call** (`Hal/<Arch>/RuntimeStubs.S`, `Core/Rt/InterfaceDispatch.cs`, `InterfaceResolution.cs`, `NativeFormat.cs`; the runtime's `DispatchResolve.S`, `CachedInterfaceDispatch.cs`, `Dispatch.cs` and `DispatchResolve.cs` in `dotnet/runtime` v11.0.1):

1. **Hit.** The stub loads the object's `MethodTable` (a null `this` faults here) and the cell's cached type with acquire ordering. If they match, it jumps to the cached target.
2. **Miss.** The stub saves the integer and FP argument registers (x64 `rdi`–`r9` and `xmm0`–`xmm7`; arm64 `x0`–`x8` and `q0`–`q7` under a frame record; riscv64 `a0`–`a7` and `fa0`–`fa7` under a frame record in RyuJIT's layout) and calls `DkResolveInterfaceDispatch(this, cell)`.
3. **Cell to interface.** The cell's index in section 210 indexes a NativeFormat array in section 209, whose entry holds the interface type, as an index into the native references table (section 331, 32-bit relative pointers), and the interface slot. ILC stores an entry only for the first cell of each target method and every 100th after it, and the lookup walks back to the nearest.
4. **Interface to code.** The object's dispatch map, then each base type's: first the standard entries, then the default-interface ones. A matched implementation slot below the vtable size is read from the object's own vtable, so an override in a subclass wins; a higher one from the sealed vtable of the type that matched.
5. **Cache.** `dk_dispatch_cell_publish` fills an empty cell once, writing the target and then the type with release ordering, so a reader on another CPU (M5) that sees the type also sees its target. A cell that already caches another type is resolved each time; a global cache can be added if measurements show the need.
   An array has no base type to walk: the interfaces of a `T[]` (`IList<T>`, `IReadOnlyList<T>`, `IEnumerable<T>` and their non-generic forms, #47) come from the corlib's `Array<T>`, which ILC copies into each array type's own dispatch map. The search reads that map and stops; its related type is the element type, never a base.
6. **Failures panic:** a generic virtual method cell, an interface method that only generic variance could match, a diamond or reabstracted method, or no implementation at all.

MOOS exports no interface-dispatch symbol at all, so its kernel cannot use interface calls that ILC does not devirtualise; it is no model for this helper. MOOS does show the pattern for the simpler helpers: each one is a C# `[RuntimeExport]` method (`https://github.com/nifanfa/MOOS/tree/6dc9964fb030b1c0b107c0a2da8b69bacb2716c2`). zerosharp is not archived or used as a source, because its repository has no licence.

### Casts

`Core/Rt/Casting.cs` follows the runtime's `AreTypesAssignableInternalUncached` (`TypeCast.cs`), without the cast cache and without generic variance:

- a class is assignable to itself, its base classes and `object`;
- to an interface its interface map lists (a value type only when boxed);
- an interface only to `object`;
- an array to an array of the same shape whose element type it is assignable to, where primitive element types of the same size and signedness family match (`int[]` is `uint[]`, `bool[]` is not `byte[]`);
- and to `System.Array` or `object`.

Where only generic variance could decide, the helpers panic with `cast needs generic variance` rather than answer wrongly; the analyzer rejects variant type parameters in kernel code (plan §21).

### Stack cookie

`__security_cookie` (`Hal/Common/StackCookie.S`) sits alone in the page at the start of the writable segment, `.dk_read_only_after_boot` in `common.ld`. `Core/Boot/StackCookie.cs` sets it right after CPU detection, before any function with a guarded buffer runs (one already on the stack would fail its check on return) and before the switch to the kernel's page tables, which map that page read-only.

The value is SipHash-2-4 (`Core/Boot/SipHash24.cs`, checked against the reference vectors) over, in order:

1. two reads of the CPU's hardware random number generator, when it has one (`IHalCpu.TryReadHardwareRandom`): RDSEED, else RDRAND, each retried a bounded number of times on x64; `RNDR` on arm64; four 16-bit `ES16` reads of the Zkr `seed` CSR on riscv64;
2. the device tree's `/chosen/rng-seed`, up to 512 bytes, which is then wiped from the tree;
3. 64 reads of a free-running counter (`IHalCpu.ReadCycleCounter`: the TSC, `CNTVCT_EL0`, the `time` CSR).

Boot reports the sources, never the value: `stack cookie: RDSEED, counter jitter` on x64 under QEMU, `stack cookie: device tree seed, counter jitter` on riscv64, and on arm64 (cortex-a72 has no `RNDR`, and the device tree is hidden under ACPI) `stack cookie: counter jitter` followed by `warning: stack cookie from counter jitter only: no hardware random source or device tree seed` (plan §21). With `-cpu rv64,zkr=true` riscv64 reports `Zkr seed, device tree seed, counter jitter`: OpenSBI lets S-mode read `seed`.

### Test scenarios

`Core/Boot/RuntimeScenarios.cs`, run on every architecture by `RuntimeTests`:

- **`runtime`** checks each feature: classes holding references, virtual calls, interface calls through cells that see five types and through one that sees one, default interface methods, casts, covariant arrays, boxing (enums and `Nullable` included), generics over structs, `Span<T>` and `stackalloc` (with `CopyTo` over overlapping spans, `Fill` and `Clear`), `new string`, delegates (static, instance and a capturing lambda), and copies of structs holding references. It prints `runtime: <n> checks passed` and ends boot with success.
- **`bad-cast`**, **`array-store`** and **`throw`** must panic, naming the types.
- **`stack-overrun`** writes 128 bytes past a `stackalloc` buffer; the cookie check must panic `fail-fast` before the smashed return address is used.
- **`write-cookie`** writes to the cookie after boot, which must fault with `permission denied`.

Host tests: `MethodTableTests`, `CastingTests`, `InterfaceResolutionTests` (types laid out by `TypeArena` in unmanaged memory), `NativeFormatTests` (blobs from `NativeFormatWriter`, which follows the reader's rules rather than ILC's writer byte for byte; the `runtime` scenario covers ILC's own output), `ReadyToRunHeaderTests`, `GcStaticRegionTests`, `SipHash24Tests`, and the data-symbol and `/chosen` lookups in `ElfSymbolTableTests` and `DeviceTreeTests`.

### Refreshing the lists after an ILC version bump

1. Change `IlcVersion` in `build/ilcompiler/IlCompiler.Restore.csproj`, and the SDK pin in `global.json` if it changes too.
2. Run `build/build.sh --arch all`. For each `Expected type|method|field '…' not found` error, add a fail-fast stub to `DotKernel.Corlib` under the namespace and type named. Check the new member's signature against the `dotnet/runtime` source at the new tag, and archive that source under `research/`.
3. Run `build/test.sh`. If `RequiredSymbolsTests` fails, its message names each symbol ILC now demands and each it no longer demands. Edit `build/ilc-native-symbols/<arch>.txt` to match. Keep the file sorted in byte order, one symbol per line.
4. Update the tables in this section for each symbol added or removed, and give each new one a kernel definition.
5. If the ReadyToRun header's major version changed, boot stops at `RuntimeStartup`: compare `ModuleHeaders.cs` and the section ids the kernel reads at the new tag before raising `ReadyToRunHeader.MajorVersion`.

## Interrupts and time

M4 adds interrupts and time. `IHalIrq` finds the interrupt controller and routes device lines; `IHalTimer` gives a monotonic clock and a one-shot timer; `IHalCpu` gains `EnableInterrupts`, `DisableInterrupts` and `WaitForInterrupt`, which sleeps with interrupts masked and wakes on a pending one, so none is lost. `InterruptStartup` (`Core/Interrupts/`) runs once the kernel is on its own page tables and prints:

```
interrupts: x2APIC + IOAPIC, 24 inputs, legacy PIC masked
clock: HPET 100.00 MHz
timer: LAPIC 62.58 MHz, calibrated against HPET
```

or `interrupts: not available` when the platform describes no controller the HAL can drive. Interrupts stay masked until something enables them.

**Platform description.** `FirmwareTables` (`Core/Boot/`) keeps the RSDP's physical address and the memory-map ranges that may hold ACPI tables (ACPI reclaimable, ACPI NVS, reserved-mapped), copied before boot memory is reclaimed, and prints `ACPI: RSDP revision 2, XSDT with 6 tables` (or `ACPI: none`). It also copies the device tree into kernel frames, up to the end of its last block (`FlattenedDeviceTree.UsedSize`; edk2's arm64 blob claims 1 MiB + 4 KiB for 8 KiB of tree, `.learnings/edk2-device-tree-is-padded.md`), and prints `device tree: <n> bytes` (or `none`). On QEMU, x64 and arm64 have only ACPI, arm64 under `acpi=off` and riscv64 only a device tree. `FlattenedDeviceTree` finds nodes by any string of their `compatible` list and reads `reg` with the parent's cell counts (`DeviceTreeTests`). `Hal/Common/Acpi/` (host-tested in `AcpiTableTests`) walks the XSDT, or the RSDT before ACPI 2.0, and checks every table before use: inside those ranges, at least a header long, checksum zero, the signature asked for. It reads the MADT entries the kernel uses, the HPET table and the FADT's PM timer; offsets follow ACPICA's headers (`research/index.md`, "ACPI table layouts"). The HAL gets the tables, the direct map and `KernelAddressSpace.MapDevice` through `PlatformAccess`, so it stays independent of the core.

**Dispatch.** An interrupt trap decodes as `TrapKind.Interrupt`. `InterruptDispatcher` asks `IHalIrq.Acknowledge` what it is: the timer goes to `Tick`, a device number to the handler registered for it (a fixed table of 16, so nothing allocates), and spurious interrupts are counted. A device interrupt with no handler is masked and logged once. Handlers run with interrupts masked; there is no nesting. `Tick` makes a 10 ms periodic tick by re-arming the one-shot timer from its own interrupt; the scheduler (M5) replaces it. Counts become nanoseconds through `Hal/Common/Time/TimeConversion.cs`, exact without 128-bit arithmetic for frequencies below 2^34 Hz (`TimeConversionTests`).

**x64** (`Hal/X64/`):

| Vectors | Use |
|---|---|
| 0x00–0x1F | exceptions |
| 0x20–0x2F | the legacy 8259 pair, remapped here and masked (MADT PCAT_COMPAT); anything arriving is spurious |
| 0x30–0xEF | device GSIs, one vector each, allocated as they are enabled |
| 0xF0 | the LAPIC timer |
| 0xFE | LAPIC errors |
| 0xFF | LAPIC spurious (no EOI) |

- `LocalApic`: x2APIC through MSRs when CPUID.01H:ECX[21] says so, otherwise xAPIC through its MMIO page (the MADT's address, or its override). LINT0/LINT1 follow the MADT's NMI entries for the boot CPU, otherwise masked.
- `IoApic`, `X64Irq`: every I/O APIC from the MADT, fully masked at start; ISA IRQs map to GSIs through the interrupt source overrides (edge, active high where none exists). Enabling a GSI routes it to the boot CPU's APIC ID.
- `X64Timer`: the LAPIC timer, divided by 16, in one-shot mode. It and the TSC are calibrated together over one 20 ms window, interrupts off, against the HPET, else the ACPI PM timer (24 or 32 bits, port or MMIO), else the PIT's channel 2 polled through port 0x61. The clock is the TSC when CPUID.80000007H:EDX[8] reports it invariant; otherwise a 64-bit HPET main counter; otherwise the TSC with `warning: clock: TSC is not invariant`. QEMU's TCG reports no invariant TSC, so the tests run the HPET clock, and the TSC with the warning under `hpet=off` (`.learnings/qemu-tcg-has-no-invariant-tsc.md`). The calibration arithmetic, the only test the PIT path gets, is in `TimerCalibrationTests`.
- Device registers are read and written through `dk_mmio_read32`/`dk_mmio_write32`/`dk_mmio_read64` (`Hal/X64/Cpu.S`), which the JIT cannot merge or reorder.

**arm64** (`Hal/Arm64/`), reporting for example `interrupts: GICv3, 256 inputs, described by ACPI`, `clock: CNTVCT 62.50 MHz` and `timer: CNTV 62.50 MHz`:

- `Arm64Irq` takes the GIC from the MADT (GICD for the distributor and version, GICR ranges or the boot CPU's GICC, matched by MPIDR, for the redistributor and the GICv2 CPU interface) or from the device tree (`arm,gic-v3`: `reg` 0 distributor, 1 redistributor region; `arm,cortex-a15-gic`, `arm,gic-400`, `arm,cortex-a7-gic`: 0 distributor, 1 CPU interface). A version of 0 is read from `GICD_PIDR2`; GICv4 is driven as GICv3.
- `GicDistributor`: every SPI masked at one priority; enabling one sets its trigger (`ICFGR`) and routes it to the boot CPU, by affinity (`IROUTER`, GICv3) or target mask (`ITARGETSR`, GICv2). GICv3 SPIs are Group 1; GICv2 SPIs stay in the reset Group 0, because a GICv2 without the Security Extensions reads a Group 1 interrupt as spurious (1022) unless `AckCtl` is set (`.learnings/gicv2-group-1-reads-as-spurious.md`).
- `GicV3`: the boot CPU's redistributor is the frame whose `GICR_TYPER` affinity matches MPIDR, walking frames of `0x20000` (`0x40000` with `VLPIS`) until `Last`; it is woken through `GICR_WAKER`, and the CPU interface is used through `ICC_SRE_EL1`, `ICC_PMR_EL1`, `ICC_BPR1_EL1`, `ICC_IGRPEN1_EL1`, `ICC_IAR1_EL1` and `ICC_EOIR1_EL1`. At most 16 MiB of redistributor region is mapped. `GicV2`: the memory-mapped CPU interface, both groups enabled, `FIQEn` clear. INTIDs 1020–1023 are spurious.
- `Arm64Timer`: the clock is `CNTVCT_EL0` at `CNTFRQ_EL0`; the one-shot sets `CNTV_CVAL_EL0` and enables `CNTV_CTL_EL0`. Its PPI is the GTDT's virtual timer, or the device tree's `arm,armv8-timer` `virt` entry (`hyp-virt` when the kernel runs at EL2, where VHE sends the same register names to the EL2 virtual timer), else the BSA's 27 (EL1) or 28 (EL2). The timer is level-triggered, so acknowledging its interrupt disables it until the tick re-arms it.
- `Arm64Platform.TryStartSerialReceive`: the console PL011 and its SPI from the SPCR (PL011 type, GIC interrupt) or the `arm,pl011` node; used only when it is the UART at `0x0900_0000` the console writes to. Receive and receive-timeout interrupts are both enabled, so a burst below the FIFO's trigger level still interrupts.

**riscv64** (`Hal/RiscV64/`), reporting for example `interrupts: PLIC, 95 inputs, S-mode context`, `clock: time 10.00 MHz` and `timer: Sstc 10.00 MHz`:

- `RiscV64Irq` reads the device tree only. The boot hart's `cpu` node (by the hart ID `RiscV64Cpu.BootHartId` kept from Limine) has a `riscv,cpu-intc` child; a controller's entry for that hart's S-mode is the position of the pair `<that phandle 9>` in its `interrupts-extended`. A `riscv,aplic` domain with such an entry delivers directly through that IDC (`APLIC, … direct delivery`); one whose `msi-parent` IMSIC has the entry delivers by MSI to that interrupt file (`APLIC + IMSIC, … MSI delivery`); otherwise the PLIC's (`sifive,plic-1.0.0` or `riscv,plic0`) context is used. QEMU's AIA machines list an M-level APLIC too, which has no S-mode entry (`.learnings/qemu-riscv64-aia-device-tree.md`).
- `Plic`: every source at priority 0 and disabled at start; enabling sets priority 1; claim and complete through the context. `Aplic`: `sourcecfg` from the line's trigger and polarity, `target` with the hart index and priority 1 (direct) or EIID = source number (MSI), `setienum`; direct-mode claims read the IDC's `claimi`. In MSI mode a level source is re-pended through `setipnum` on completion, because the APLIC ignores its wire until it drops. The MSI addresses are the firmware's. `Imsic`: `eidelivery`, `eithreshold` and `eie` through `siselect`/`sireg`, claims through `csrrw stopei, x0`.
- `RiscV64Timer`: the clock is the `time` CSR at `/cpus` `timebase-frequency`; the one-shot is `stimecmp` when the hart reports Sstc, otherwise SBI `set_timer`. Acknowledging the timer pushes the compare to its maximum, since STIP stays pending until it moves past the count.
- `RiscV64Platform.TryStartSerialReceive`: the `ns16550a` node whose `interrupt-parent` is the chosen controller, mapped with its `reg-shift`, receive interrupt enabled (`Ns16550`). The console itself still writes through the SBI debug console.

**Exit scenarios** (`Core/Boot/InterruptScenarios.cs`): `tick` logs `tick <n> at <ms> ms` ten times, fails if a tick comes less than 9 ms after the last, and ends with `tick: 10 ticks in <ms> ms`. `serial-receive` enables the console UART's receive interrupt (`IHalPlatform.TryStartSerialReceive`; COM1 on ISA IRQ 4 on x64), logs `serial-receive: waiting`, logs `serial-receive: byte 0x<hh> on irq <n>` per byte, and ends once it has read `dk\n`, or fails after 30 s. `InterruptTests` runs the tick on x64 in x2APIC mode, xAPIC mode (`-cpu max,-x2apic`) and without an HPET (`-machine q35,hpet=off`), on arm64 under GICv3 and GICv2 (`gic-version=`), each with ACPI and with `acpi=off`, and on riscv64 on the PLIC, with the SBI timer (`-cpu rv64,sstc=false`), and under `aia=aplic` and `aia=aplic-imsic`; it types `dk\n` into the serial port once the kernel waits (`ExternalProcess.WaitForLineAsync`, `WriteInputAsync`), on x64, on arm64 with ACPI on GICv3 and with the device tree on GICv2, and on riscv64 under all three controllers.

## Atomics and locks

**Atomics** come from the corlib, as in any .NET code: `System.Threading.Interlocked` (`CompareExchange`, `Exchange`, `Add` for `int` and `long`, `MemoryBarrier`) and `System.Threading.Volatile` (`Read` and `Write` for `int`, `uint`, `long`, `ulong`). They are `[Intrinsic]` with bodies that call themselves, as CoreLib's are, and the JIT expands them inline; `ExchangeAdd` is internal, as in CoreLib, so `Add` is the public operation and kernel code built on it also compiles in the host tests. The C# `volatile` keyword needs `System.Runtime.CompilerServices.IsVolatile` in the corlib (CS0518 without it), and C# allows no `volatile long`, so the 64-bit `Volatile` forms go through `nint`. What ILC/RyuJIT 11.0.1 emits, read from the built kernels (`research/index.md`, "dotnet/runtime 11.0.1: Interlocked, Volatile and the .NET memory model"):

| | CompareExchange | Exchange / Add | MemoryBarrier | Volatile.Read | Volatile.Write |
|-|-|-|-|-|-|
| x64 | `lock cmpxchg` | `xchg` / `lock xadd` | `lock or [rsp], 0` | `mov` | `mov` |
| arm64 (ARMv8.0) | `ldaxr`/`stlxr` loop, `dmb ish` | the same loop, `dmb ish` | `dmb ish` | `ldar` | `stlr` |
| riscv64 | `lr.w.aqrl`/`sc.w.aq` loop | `amoswap.w.aqrl` / `amoadd.w.aqrl` | `fence rw, rw` | `fence rw, rw; lw` | `fence rw, rw; sw` |

**riscv64 gaps.** `Volatile.Read` fences *before* the load and not after it, so later loads and stores can be performed before it under RVWMO: it is not an acquire (any `volatile` field read compiles the same way). Its compare-exchange ends in `sc.aq`, which the ISA says orders no more than a plain `sc` (the JIT's source means `.rl`), so on riscv64 `CompareExchange` is an acquire through its `lr.aqrl` but not a full fence. `IHalCpu.LoadAcquire` is the acquire load everywhere: `Volatile.Read` on x64 and arm64, and on riscv64 `Volatile.Read` followed by `Interlocked.MemoryBarrier()`. Analyzer **DK0006** (`tools/Analyzers/KernelOrderingAnalyzer.cs`) rejects `Volatile.Read` outside `DotKernel.Hal` and any `volatile` field (`.learnings/riscv64-jit-volatile-read-is-not-acquire.md`). A must-expand intrinsic the JIT cannot expand (byte or short compare-exchange on riscv64) compiles without error and fails at run time, so the corlib declares only the widths above.

**Interrupt state** (`IHalCpu`): `SaveAndDisableInterrupts()` returns an `InterruptState` (whether interrupts were on: RFLAGS.IF, DAIF.I, `sstatus.SIE`) and masks them; `RestoreInterrupts` enables them again only if they were on; `InterruptsEnabled` reads the flag. `SpinWaitHint()` is `pause` on x64, `yield` on arm64 and Zihintpause's `pause` on riscv64 (a `fence` hint encoding, `0x0100000f`, legal on every RV64).

**`Core/Sync/SpinLock`** is a ticket lock (plan §21, 2026-12-17): two 32-bit counters, `next` and `serving`, in a struct so a lock can live in a static before the heap exists. Every operation takes the lock by `ref` (`SpinLock.Acquire(ref s_lock)`), which C# refuses for a `readonly` field, so no caller can lock a copy. A waiter takes a ticket with `Interlocked.Add` (a full barrier on all three) and spins on `HalCpu.LoadAcquire(ref serving)` with `SpinWaitHint`; the holder releases with `Volatile.Write(ref serving, serving + 1)`, a release on all three. The counters wrap modulo 2³². The waiting loop (`Wait`) is kept out of line, so it is not copied into every caller and its instructions can be checked.
- `Acquire` masks interrupts before waiting and returns the earlier state; `Release` restores it. An interrupt handler, or a preempting thread from the scheduler on, could otherwise wait forever for a lock its own CPU holds.
- `AcquireMasked`/`ReleaseMasked` are for code already running with interrupts masked, and panic (`spinlock taken with interrupts enabled`) otherwise.
- `TryAcquire` takes the lock only if nobody holds or waits for it (compare-exchange of `next` from `serving`), for paths that must not wait.
- Releasing a lock with every ticket served panics (`released a spinlock nobody holds`).

**Tests.** `SpinLockTests` (host) runs the lock dual-compiled on host threads, each with its own simulated interrupt flag (`tests/Host/Infrastructure/HostCpu.cs`): mutual exclusion for 8 threads × 100 000 increments, first-come first-served order, `TryAcquire`, the 2³² wrap, interrupt state and the two panics. `SpinLockTests` (integration) boots `spinlock`, which checks the interrupt state on one CPU and that the 10 ms tick is held off for 35 ms while the lock is held and arrives after the release, and `spinlock-unmasked`, which must panic. The test host is x64, whose ordering QEMU's MTTCG passes through to arm64 and riscv64 guests, so no test there can show a reordering; `LockCodeGenerationTests` pins the instructions instead: `lock xadd` on x64; `ldaxr`/`stlxr`, `dmb ish`, `ldar` in the wait and `stlr` in the release on arm64; `amoadd.w.aqrl`, `fence rw, rw` right after every load of `serving` and right before its store on riscv64. Several CPUs contending for one lock arrive with SMP (#24).

## Threads and context switch

**Stacks** (`Core/Mm/KernelStackLayout.cs`, `KernelStacks.cs`). Every kernel stack is 16 KiB in the upper half of a 32 KiB-aligned slot whose lower half is an unmapped guard, so inside a stack address bit 14 is 1 and in its guard 0. Thread stacks come from a 4 GiB window at `0xFFFF_FFFD_0000_0000` (below the heap's large-object window), mapped read-write and never executable, frames owned by the kernel; freeing a stack unmaps and invalidates it. The boot stack and the emergency stack (`Hal/Common/BootStack.S`) have the same shape in `.bss`, and the kernel's tables leave the 16 KiB below each unmapped (`KernelAddressSpace.MapWritableSegment`). 16 KiB is about seven times the deepest the boot stack went in any scenario, panics included (2184 bytes on x64, 1360 on arm64, 1264 on riscv64, measured 2026-12-17).

**Overflow** (decided 2026-12-17, plan §21). A fault in a guard is delivered on the stack that overflowed, so the entry would fault again and keep stepping down into whatever is mapped below. x64 is safe as it stands: the second fault becomes a double fault on IST1, and the dispatcher reports `panic: kernel stack overflow` when the saved CR2 (`TrapKind.DoubleFault`) lies in a guard. arm64 and riscv64 check before storing anything: each arm64 vector entry exchanges `sp` and `x0` through `add`/`sub` (as Linux does) to test bit 14 of the frame it reserves with `tbz`; the riscv64 entry parks `t0` in `sscratch` and shifts the bit into the sign. On a guard they move to the emergency stack and call `dk_kernel_stack_overflow(frame address, pc, fault address)`, which panics with `kernel stack overflow`, the pc's symbol and the addresses; the interrupted registers were never saved. arm64 parks the frame address in `TPIDR_EL0`, the user thread pointer, which only a kernel-mode trap can overflow and the report then stops the machine. Since user mode (#29) riscv64 parks `t0` in `sscratch` only on the kernel path, after the `sscratch` swap ([User mode](#user-mode)). #24 made the emergency stack per-CPU. `IHalContext.StackSizeShift` returns the bit the assembly tests (`dk_kernel_stack_shift`), and `KernelStacks.Initialise` panics if it is not the kernel's.

**`IHalContext`** (`Hal/<Arch>/Context.S`). `Switch(save, next)` is an ordinary call that saves only what the ABI says a call preserves (plan §21, 2026-12-17: the rest of a preempted thread's state is in its trap frame, on its own stack), stores the stack pointer through `save`, loads `next` and returns into whatever saved it. `PrepareStack(top)` lays out the same frame for a new thread, returning into the architecture's `dk_thread_trampoline`, which ends the frame chain and calls `dk_thread_entry`:

| | Saved by the switch, from the saved stack pointer up | First frame |
|-|-|-|
| x64 | FCW (2 bytes), MXCSR at +4, `r15`, `r14`, `r13`, `r12`, `rbx`, `rbp`, return address (64 bytes) | FCW `0x037F`, MXCSR `0x1F80`, returns with `rsp` 16-byte aligned and a zero above |
| arm64 | `x19`–`x28`, `x29`, `x30`, `d8`–`d15`, FPCR (176 bytes), then `clrex` | all 0, FPCR 0, `x30` = trampoline |
| riscv64 | `ra`, `s0`–`s11`, `fs0`–`fs11`, `fcsr` (208 bytes), then `sc.d` to a scratch word to drop any reservation | all 0, `fcsr` 0, `ra` = trampoline |

**`Core/Threading`.** `KernelThread` holds the name, state (`Ready`, `Running`, `Blocked`, `Sleeping`, `Exited`), stack and saved stack pointer, and its scheduling entity. `Scheduler` ([Scheduler](#scheduler) since #26): `Initialise` makes the boot context the boot CPU's current thread on the boot stack; `Create`, `Start`, `Yield`, `Sleep`, `Block`, `Wake`, `Join`. Every switch happens with the scheduler's lock held and interrupts masked, and the thread that resumes releases it: after its own switch returns, or in `dk_thread_entry`, which then enables interrupts and calls the start function. An exited thread's stack is freed by the next thread to run. Preemption: `Tick.OnTimer` asks for a switch when another thread is ready, and `InterruptDispatcher.Handle` switches after the controller's end-of-interrupt (`Scheduler.PreemptIfRequested`); the preempted thread returns from that interrupt when its turn comes.

**Locks.** Preemption makes even one CPU concurrent, so the heap, the frame allocator and edits of the kernel's tables now take spinlocks: the heap's or the stack allocator's first, then the page-table lock (`KernelAddressSpace.Map`, `Unmap`, `MapDevice`), then the frame allocator's, innermost. With several CPUs the log keeps lines whole ([Multiprocessor start-up](#multiprocessor-start-up)).

**Tests.** `ThreadTests` boots three scenarios (`Core/Boot/ThreadScenarios.cs`, assembly in `Hal/<Arch>/ThreadTest.S`) on every architecture: `threads` (four threads each fill every callee-saved register and the FP rounding control with their own pattern, yield 200 times and check after each), `preempt` (four threads fill every general and FP/SIMD register and spin without yielding until the tick has preempted each at least 3 times, then check), and `stack-overflow` (a thread recurses until it panics with `kernel stack overflow` and the recursing function's name). The first two also check that every thread's stack and frames came back. `KernelStackLayoutTests` (host) checks the bit-14 arithmetic. With the switch made to clobber `r12`, `threads` fails as it should.

## Multiprocessor start-up

**Limine's MP request** (`Hal/Common/Limine/MpRequest.cs`; on x64 flag 0 asks for x2APIC when the CPU has it, the mode `X64Irq` chooses too). Limine starts every CPU it finds and parks the others inside its own memory; the MP response and each CPU's `limine_mp_info` are there too. `IHalSmp.Initialise` copies each CPU's hardware ID (LAPIC ID, MPIDR affinity fields, hart ID; up to 64 CPUs), and `IHalSmp.Start` writes the CPU's `CpuLocal` into `extra_argument` and then `dk_ap_entry` into `goto_address` with an atomic exchange, the release the protocol asks for. So `kmain` reclaims bootloader memory only after `Cpus.StartOthers` has seen every CPU online (or waited 5 s and reported the ones that did not start). The layouts differ per architecture: x64 response `cpu_count` at 16 and `cpus` at 24, info `lapic_id` at 4, `goto_address` at 16, `extra_argument` at 24; arm64 and riscv64 response `cpu_count` at 24 and `cpus` at 32, info hardware ID at 8, `goto_address` at 24, `extra_argument` at 32.

**Per-CPU data.** Each CPU has a `CpuLocal` block (`Hal/Contracts/CpuLocal.cs`) in a kernel frame: self pointer (offset 0), index (8), emergency stack top (16, read by the arm64 and riscv64 overflow paths), hardware ID, pending IPI reasons, flags (online, translating through the kernel's tables, interrupt depth, handling a trap, preempt requested), the running thread's log line, and four slots the HAL keeps per CPU (the GICv3 redistributor frame). The per-CPU register points at it: x64 `IA32_GS_BASE` (`dk_load_gdt` keeps it across the segment reloads, since loading a selector into GS resets the base; `.learnings/x64-gs-selector-load-clears-gs-base.md`), arm64 `TPIDR_EL1`, riscv64 `tp` (each `Entry.S` zeroes it first; the riscv64 trap return no longer restores `tp`, because a preempted thread may resume on another hart). `swapgs` and the user values of these registers arrive with M6.

**An AP's start** (`Core/Smp/Cpus.StartHere`, from `dk_ap_entry` in each `Entry.S`, which turns FP/SIMD on and, on arm64, selects `SP_ELx` keeping Limine's stack): on Limine's stack and tables, `HalCpu.EnableFeatures` (now run on every CPU: EFER.NXE must be set before the kernel's tables, which use NX), `IHalMmu.InitialiseCpu` (x64 PAT; arm64 MAIR and the boot CPU's TTBR0, which maps the UART) and `Activate`, the per-CPU pointer, `IHalTrap.InitialiseCpu` (x64: its own GDT and TSS, with IST stacks from `KernelStacks`, and the shared IDT; arm64 `VBAR`; riscv64 `stvec`), `IHalIrq.InitialiseCpu` and `IHalTimer.InitialiseCpu`, then `Scheduler.EnterIdle` switches onto its idle thread, which marks the CPU online and starts its tick.

| | Interrupt controller, per CPU | Timer, per CPU | IPI |
|-|-|-|-|
| x64 | LAPIC in the boot CPU's mode, SVR, TPR, the MADT NMI entries for its ACPI UID | LAPIC timer, same divider and the boot CPU's calibration | vector `0xF1` through the ICR: x2APIC MSR `0x830` (`dest << 32`, level-assert, fixed, physical), or xAPIC `0x310`/`0x300` with interrupts masked, waiting for delivery status |
| arm64 GICv3 | its own redistributor (found by MPIDR in the mapped region, woken), SGI 1 enabled, the CPU interface | the virtual timer's PPI in its redistributor | SGI 1 through `ICC_SGI1R_EL1` (Aff3, Aff2, Aff1, RS = Aff0 / 16, target bit Aff0 % 16), after `dsb ish` |
| arm64 GICv2 | the banked CPU interface, SGI 1 enabled in the banked distributor bits, its own `ITARGETSR` bit recorded | the PPI in the banked distributor | SGI 1 through `GICD_SGIR` with the target's interface bit, after `dsb ish`; the end of interrupt echoes the whole IAR (sender in bits 12:10) |
| riscv64 | under AIA-MSI its own S-level IMSIC file, with the IPI identity enabled | `sie.STIE`, its own compare | AIA-MSI: identity sources + 1 written to the target hart's file (`riscv,guest-index-bits` stride, one group only); otherwise SBI `sbi_send_ipi` (supervisor software interrupt, cleared in `sip`); `fence iorw, iorw` first |

Device interrupts stay routed to the boot CPU. ESR and FAR are written only by synchronous exceptions, so `Arm64Trap.Decode` reads them only then: on a CPU Limine started they still held an abort from before the kernel ran, and the first IRQ there was decoded as one (`.learnings/arm64-esr-is-stale-for-interrupts.md`).

**IPIs** (`Core/Smp/Ipi.cs`): one per architecture, the reasons as bits in the target's `CpuLocal.PendingIpis`, set with a compare-exchange (a full barrier) before the HAL signals: reschedule (an idle CPU picks up a newly ready thread), TLB shootdown, stop (a panic elsewhere), and ping (tests).

**TLB shootdown** (`Core/Mm/TlbShootdown.cs`). `KernelAddressSpace.Unmap(start, pages, frames)` unmaps under the page-table lock and then, with no lock held, makes every CPU drop the pages before returning, so the caller may free the frames and reuse the addresses. arm64 broadcasts (`tlbi vaae1is`, or `vae2is` at EL2, then `dsb ish`, `isb`). x64 and riscv64 send the shootdown IPI to every CPU translating through the kernel's tables and wait for each to invalidate; while waiting, a CPU serves shootdowns sent to it, with interrupts masked from taking the request until it is served (#162), and nothing waits while holding another lock (a CPU spinning on that lock with interrupts masked could never answer), so the heap frees a large object in three steps: claim it under its lock, unmap and free the frames with no lock held, give the addresses back under the lock. SBI RFENCE is not used: SBI does not promise that it returns after the other harts have fenced.

**Log lines.** Each thread collects its text in a `LogLine` and writes it whole. It has room for the longest `DebugPrint` with the name before it, so programs' lines never mix (#172). A longer line of the kernel's own goes out in parts.

**Shared state.** A run queue, lock, current and idle thread per CPU ([Scheduler](#scheduler)); a thread switched out on one CPU can be taken by another only under that CPU's lock, so its saved stack pointer is written first. The tick and its count are per CPU. The trap dispatcher's nesting flag is per CPU. Interrupt-handler registration takes a lock. Log text collects in each thread's line buffer (`Core/Debug/LogLine.cs`) and goes out a line at a time under the console lock; interrupt handlers and panics write straight through. The first CPU to panic sends the others the stop IPI and reports, printing `on CPU <n>` when there are several; a CPU that panics later halts without printing.

**Tests.** `SmpTests` boots `smp` (`Core/Boot/SmpScenarios.cs`) on each architecture with `-smp 4` and `-smp 8,sockets=1,cores=4,threads=2`, and with x64 xAPIC, arm64 GICv2 and GICv3 from ACPI and the device tree, and riscv64 PLIC, APLIC and APLIC + IMSIC: every CPU online with the expected IPI mechanism; two threads per CPU add 100 000 each to one counter under one spinlock with nothing lost, and between them run on every CPU; every other CPU answers a ping; a page mapped to frame A and read on every CPU (from the ping), then remapped to frame B, reads B everywhere. With the x64 shootdown IPIs left out, that last check fails as it should. Then four threads per CPU, half of them with interrupts masked, ask for 5,000 shootdowns each; before #162 this stopped every CPU for good. `smp-panic` raises a panic from a ping on another CPU and expects its report and exit status 35.

## CPU topology

**The record** (`Hal/Contracts/CpuPlace.cs`): package, cluster, core and thread IDs (SMT siblings share package, cluster and core), the ID of the last-level cache, the NUMA node, a capacity from 1 to 1024 with a `CoreClass` (Unknown, Performance, Efficiency), the raw relative performance the platform gave, where the IDs came from, and up to four caches (level, type, size, line, sharers). Each CPU fills it itself with `IHalCpu.DescribeThisCpu` after its interrupt set-up (x64 must run CPUID on the CPU it describes); `Core/Smp/Topology` renumbers the IDs densely in CPU order once every CPU is online, turns relative performance into capacity and class, and reports `topology: 1 package, 4 cores, 8 threads, 1 node, 1 last-level cache, from CPUID leaf 0xB` and the boot CPU's caches (`caches: L1d 32 KiB shared by 2, …`). The `topology` scenario prints one line per CPU.

**x64** (`Hal/X64/Topology/`). The leaves are captured once into a `CpuidSnapshot` (each only below its MAX_LEAF, since an out-of-range leaf returns the highest basic leaf's data), so the decoding is pure code the host tests feed. `X64Topology.Describe<TVendor>` takes the domain shifts from leaf 0x1F, else 0x0B (both vendors document it), else the vendor's legacy leaves, and splits the x2APIC ID: thread below the SMT shift, core (with the package bits, so unique) above it, cluster above the core domain (a module or die under 0x1F), package above the last. `ICpuVendor` (plan §21, the first vendor-specific behaviour) is implemented by the structs `IntelTopology` (legacy: leaf 1's count with HTT split by leaf 4's cores; caches: leaf 4; hybrid: leaf 7 EDX[15] and leaf 0x1A's core type, 0x40 Performance and 0x20 Efficiency, which the SDM says ranks nothing, so capacity stays 1024 until HFI data is read) and `AmdTopology` (legacy: 8000_0008 ApicIdSize and 8000_001E's threads per compute unit; caches: 8000_001D, read only with TopologyExtensions, since it is reserved otherwise; hybrid: 8000_0026's PwrEfficiencyRanking, an order, because its CoreType values are product-specific), selected by the vendor `Detect` read and called through a struct-constrained generic, so there is no allocation or interface dispatch. The last-level cache is the highest-level cache's sharing set (APIC ID shifted by the sharers' width), else the package. The NUMA node comes from the SRAT's local APIC or x2APIC affinity for the CPU's APIC ID. QEMU's TCG `-cpu max` is AMD without TopologyExtensions, so it reports no caches; `-cpu max,vendor=GenuineIntel` fills leaf 4.

**arm64.** With ACPI, the PPTT (`Hal/Common/Acpi/Pptt.cs`): the leaf whose ACPI processor UID is the CPU's (Limine's `processor_id`, which `IHalSmp` now keeps) is a thread whose parent is the core, or the core itself; the package is the nearest ancestor flagged as a physical package (QEMU flags both its root and its socket nodes); the cluster is the core's parent when that is below the package; caches are the private resources of each node on the way up, each followed along NextLevelOfCache, the last one the last-level cache (QEMU builds none). Leaves are found as nodes no other node names as parent, since the leaf flag is ACPI 6.3+. The node comes from the SRAT's GICC affinity by UID. Without ACPI, the device tree (`Hal/Common/DeviceTree/CpuMap.cs`): `/cpus/cpu-map`'s sockets, nested clusters, cores and threads with `cpu` phandles (without sockets the machine is one package and the top-level clusters are clusters), `numa-node-id` on the `cpu` node, and `capacity-dmips-mhz` when every CPU has it (a scale: capacity = value × 1024 / the largest). With neither, MPIDR, whose Aff0 numbers threads only when MT is set (QEMU never sets it). ACPI hybrid capacities are in CPPC `_CPC` objects, which need AML (M10).

**riscv64.** The device tree as above, the `cpu` node found by hart ID. QEMU's `virt` ignores `-smp` threads and makes each NUMA node a cluster; it also gives each node its own PLIC or APLIC, so `RiscV64Irq` now searches every PLIC for the one with an S-mode context for the boot hart, as it already did for APLIC domains (`.learnings/qemu-riscv64-numa-splits-interrupt-controllers.md`).

**Tests.** `X64TopologyTests` (host) decodes recorded CPUID values: QEMU's AMD `max` (leaf 0x0B, no caches), Intel leaf 4 caches and sharing, a leaf 0x1F module level, both vendors' legacy leaves, 8000_001D only with TopologyExtensions, leaf 0x1A classes and AMD's efficiency ranking. `TopologyTableTests` (host) walks a QEMU-shaped PPTT, a cluster PPTT and one with cache chains, an SRAT with disabled entries, and device trees with sockets and threads, a big.LITTLE pair and a CPU missing `capacity-dmips-mhz`. `TopologyTests` (integration) runs `topology` with `-smp 8,sockets=1,cores=4,threads=2` on x64 (AMD and Intel vendor, and two NUMA nodes), on arm64 from the PPTT and from `cpu-map`, each with and without two NUMA nodes, and on riscv64 with two NUMA nodes.

## Scheduler

**Structure.** The policy is pure code in `Core/Sched/` (no locks, no HAL), compiled into the kernel and into the host tests, where `tests/Host/Infrastructure/SchedModel.cs` drives it on a discrete-event model of several CPUs. `Core/Threading/Scheduler` keeps what touches the machine: one `CpuSched` per CPU (its `RunQueue`, lock, current and idle thread, sleepers and a thread that exited there), the context switch, IPIs and the one-shot timer.

**Fair class** (`FairQueue`, EEVDF after Stoica and Abdel-Wahab 1995 in Linux v7.3's form). Every runnable fair entity on a CPU, the running one included, is on that CPU's list with a virtual runtime that advances by `Δ × 2^20 / effective weight` and a deadline a slice ahead; the queue's virtual time V is the weight-averaged virtual runtime, kept relative to a base so the weighted sums stay small. Pick: the eligible entity (virtual runtime ≤ V) with the earliest deadline, except that the running one keeps the CPU through its slice while eligible (Linux's RUN_TO_PARITY) but no longer than the shortest slice queued (PREEMPT_SHORT); a woken entity that is eligible with an earlier deadline and a shorter slice preempts at once. A thread that sleeps keeps its lag, clamped to the largest slice queued plus a base slice, and comes back with it inflated by `(W + w) / W`; a new thread starts at V with half a deadline. Base slice 3 ms (QEMU's emulation makes switches dearer than Linux's 0.7 ms × (1 + log₂ CPUs) assumes), 0.1–100 ms per thread. Weights are Linux's nice table (1024 at nice 0), in fixed point scaled by 2^10, with a scaled-down copy (≥ 2) for the averages. The list is scanned to pick; an augmented tree can replace it behind the same calls.

**Groups** (`SchedGroup`). Every thread belongs to one (the default is `kernel`). A fair thread's effective weight is `group weight × thread weight / the group's runnable weight on every CPU` (`Weights.Effective`), the same on every CPU, so a group's runnable threads together carry the group's weight however many there are. This is Linux's "smp" share formula, flattened; Linux's default mode grows a group's total with its busy threads and would not make equal groups equal. Each group keeps its runnable total with atomic adds; each CPU recomputes its entities' weights at every decision (`RefreshWeights`, which also rebases the queue). Equal groups then get equal CPU as long as every CPU carries the same load, which is what balancing keeps.

**Real-time class.** Priority 0–99, highest first, round-robin within a priority (10 ms slices, or the budget when budget = period). `RtBudget` is a seL4 MCS-style sporadic server with up to 8 refills: each nanosecond used comes back one period after it was really used (from when the run began, not from the refill's time, since a thread may wait for the CPU), refills merge when they touch or when the queue is full, and a waking thread's ready refill starts at the wake. So no window of one period sees more than the budget. A thread out of budget waits for its next refill; real-time threads are not stolen or balanced. Only kernel code makes a thread real-time until capabilities exist (M7).

**Idle class** runs only when a CPU has no real-time or fair work, first in, first out.

**Placement** (`Placement.Choose`, on start and wake): only online CPUs in the thread's affinity; the last CPU if it is idle; otherwise an idle CPU, preferring on hybrid machines the class that suits it (performance for real-time and fair, efficiency for idle class), then a core whose SMT siblings are all idle, then the last CPU's last-level cache, then its node; with no idle CPU, the least loaded in the same order. The views of other CPUs are read without their locks.

**Balancing.** A CPU with nothing runnable steals the first stealable entity (queued, not running, allowed here) from the nearest CPU with something to spare, taking its lock only with `TryAcquire`. A CPU with two or more runnable entities balances every 20 ms: it refreshes every CPU's weights under that CPU's lock (a CPU running one thread makes no decisions of its own, so its weights would go stale), finds the CPU whose load is furthest from its own, and moves the entity, lighter than the gap, that narrows it most, pulling or pushing and taking both locks in CPU-index order, then sends the reschedule IPI to the other CPU. The model showed that a coarse threshold left equal groups 5 % apart on 8 CPUs; with this rule they end within 0.1 %.

**Machine side.** A switch happens with the CPU's lock held and interrupts masked, and the resumed thread releases the lock of the CPU it then runs on (threads migrate), then frees a stack that exited there and wakes whoever joins it. `Start`, `Wake` and sleepers due on another CPU go through `Place`: lock the chosen CPU, charge it, enqueue, ask it to decide (the reschedule IPI when it is another CPU). `Sleep`/`SleepUntil` keep a per-CPU timer queue; `Block`/`Wake` keep a pending-wake flag so a wake before the block is not lost; `Join` blocks until the thread is reaped, then frees the thread and its entity. The work a switch leaves (placing a displaced thread, waking a joiner, publishing a loan, #39; waking the process reaper, ending a call an exit abandoned, #40) never switches itself (`Scheduler.WakeWithoutSwitch`): it only asks, and the resumed thread takes that switch in a loop at its own depth (`FinishSwitchAndPreempt`), so a thread preempted every time it resumes cannot pile frames up on its stack. **Tickless:** after every decision the CPU's one-shot timer is armed for the earliest of its running entity's slice end (only if something else could run), a real-time budget end or refill, its first sleeper, balancing (only with two or more runnable) and the scenarios' `Tick`; with none it is disarmed, so an idle CPU or one running a single thread takes no timer interrupt. `Tick` is now one of those events, re-armed a period after each tick arrives, as in M4.

**Tests.** `SchedPolicyTests` (host): weights in proportion on one CPU, EEVDF eligibility and deadlines, lag kept and clamped, group shares adding up, the budget's sliding window under random runs, budget = period, and placement. `SchedModelTests` (host, 4 and 8 CPUs in SMT pairs): busy CPUs, equal groups within 1 percentage point, no starvation between nice −10 and nice 10, a short-slice sleeper's 99th-percentile lateness under 1 ms, a real-time budget, affinity. `SchedTests` (integration) runs the M5 exit on every architecture with `-smp 4` and `-smp 8,sockets=1,cores=4,threads=2` (`sched-busy`, `sched-groups`, `sched-latency`), and with `-smp 4` `sched-rt`, `sched-affinity` and `sched-tickless`. Measured on 2026-12-17: no CPU idle, groups between 49.8 and 50.2 %, 99th-percentile lateness 0.05–0.21 ms (worst 3.5 ms), the real-time thread at 19.1 % of a 20 % budget, and no timer interrupt on idle CPUs.

## User mode

**Address spaces** (#29, `Core/Mm/AddressSpace.cs`). A user address space is a root whose lower half belongs to one process, and an ASID. User addresses are `[64 KiB, IHalMmu.UserLimit)`: 2^47 on x64 and Sv48, 2^48 on arm64, 2^38 on Sv39 (`Core/Mm/UserRange.cs`); the first 64 KiB stay unmapped so a null pointer plus a small offset faults. arm64 puts user roots in TTBR0, so the kernel's TTBR1 root is never shared. x64 and riscv64 have one root for both halves, so each user root copies the kernel's top-level entries (`PageTableEditor.CopyKernelHalf`). To keep those copies valid, `KernelAddressSpace` creates every kernel top-level table at boot (`IHalMmu.PrepareKernelRoot`, 256 tables, 1 MiB), and `Unmap` never frees a kernel table directly under a root. Pages come only from `MapZeroed`: fresh frames owned by `FrameOwner.Process(owner)` (P4), user-accessible, never global, never writable and executable at once. A failed map leaves the pages before it mapped, for the caller to destroy. `Destroy` first invalidates the ASID on every CPU, then frees every leaf, table and the root (`IHalMmu.DestroyUserHalf`), then gives the ASID back.

**Kernel mappings are global** (#29): `KernelAddressSpace` maps everything with `PageFlags.Global`, and x64 turns on CR4.PGE, so switching between user address spaces keeps the kernel's TLB entries.

**ASIDs** (`Core/Mm/AsidPool.cs`). One per address space, from a global pool: x64 PCIDs (4096) when the CPU has both PCID and INVPCID, arm64 ASIDs (16 bits where `ID_AA64MMFR0_EL1.ASIDBits` says so, with TCR_EL1.AS set and A1 clear; 8 otherwise), riscv64 satp ASIDs (ASIDLEN found by writing ones to the field and reading back). ASID 0 is never handed out: the kernel's root uses it, and so does an address space that found the pool empty, which is flushed on every switch into it. An ASID goes back to the pool only after `TlbShootdown.InvalidateAsid` has dropped it everywhere (broadcast `TLBI ASIDE1IS` on arm64, an IPI per CPU and `INVPCID` type 1 or `sfence.vma zero, asid` elsewhere). riscv64 also fences the space's own ASID on every switch into it: without Svvptc a PTE made valid since a hart last ran the space needs an `SFENCE.VMA` before the walker must see it, and the kernel does not track which spaces changed. QEMU's emulator has no PCID, nor does the development host (a Ryzen 9 5950X), so the x64 PCID path is untested; x64 runs with ASID 0 and a flush per switch.

| | User root | Switch to a user space | No user space active |
|-|-|-|-|
| x64 | own root, kernel half copied | CR3 = root \| PCID, bit 63 to keep the PCID's entries | the kernel's root |
| arm64 | TTBR0, all user | TTBR0 = root \| ASID << 48 (`dsb ishst` first) | TTBR0 = an empty table |
| riscv64 | own root, kernel half copied | satp = mode \| ASID << 44 \| root, then `sfence.vma zero, asid` | the kernel's satp |

The arm64 console reached the PL011 through Entry.S's TTBR0 identity mapping, which user roots take over, so once the kernel's tables are active it moves into the device window (`IHalPlatform.ConsoleUseKernelTables`) and TTBR0 is left empty on every CPU.

**Code and instruction fetch** (#116, `Core/Mm/InstructionCache.cs`). arm64 and riscv64 do not keep instruction fetch coherent with stores, so a CPU could run what a reused frame held before. The kernel makes written code visible to every CPU before user code can run it: `MemoryObject.Map` does so before an executable mapping exists (`MemMap`, and `MemProtect`, which maps again), and the ELF loader once Init's code is in place. W^X means nothing writes the frames afterwards.

| | `CleanInstructions` | `SynchroniseInstructions` | Reaches |
|-|-|-|-|
| x64 | nothing: fetch is coherent | nothing | every CPU |
| arm64 | `dc cvau` for each line of the direct map | `dsb ish; ic ialluis; dsb ish; isb` | every CPU |
| riscv64 | a full fence | `fence.i` | this hart; the others run it through a `TlbShootdown` request |

arm64 drops the whole instruction cache, not the addresses. The kernel writes through the direct map and the program fetches through its own mapping, and for a VIPT instruction cache (the Cortex-A53's) only that is guaranteed to drop every alias. The wait for other CPUs happens with no lock held; the object counts as moving meanwhile, so nothing maps or takes it. A thread already running that jumps to code another thread has just mapped still needs its own `isb` on arm64. QEMU's caches are coherent, so this has not been seen to matter yet: `user-spawn` checks that each executable mapping was synchronised, and `InstructionCacheCodeTests` pins the instructions.

**User threads.** `Scheduler.CreateUser(name, space, entry, stack, argument, threadPointer)` makes a kernel thread whose start function enters user mode (`IHalContext.EnterUser`); from then on it enters the kernel only through traps and interrupts. On every switch the scheduler saves the outgoing user thread's TLS register, activates the next thread's address space (or none, for a kernel thread, so a destroyed space is never left active on any CPU), and for a user thread loads its TLS register and points user-mode traps at its kernel stack (`IHalContext.SetKernelStackTop`: `CpuLocal.KernelStackTop`, and the TSS's `rsp0` on x64). A user thread's registers, FP/SIMD included, are saved in the trap frame at the top of its kernel stack on every entry, as kernel threads' are; no other save area is needed because the kernel never switches threads while in user mode. `RequestExit` makes a user thread exit at its next return towards user mode, interrupting it with an IPI if it runs elsewhere. `SetAffinity` now also works on a running thread: a thread queued on a CPU the mask leaves out moves at once, and one running there is displaced at its next switch, which the call forces.

**Entering user mode** (`EnterUser`). The frame is built in a C# local and copied by the assembly to the top of the kernel stack, from the highest word down: the thread's own call frames still lie there, so writing the frame in place overwrote a return address (found on the first run). The copy is followed by the trap exit with every register zero but the pc, the stack pointer, the first argument register and (riscv64) `tp`; FP state starts at its defaults (x64 FCW `0x37F` and MXCSR `0x1F80` with an XSAVE header of zeros, arm64 FPCR 0, riscv64 FS Initial). Interrupts are masked until the return.

**Traps from user mode.** `IHalTrap.FromUser` reads the saved CS privilege (x64), `SPSR.M[3:2]` (arm64) or `sstatus.SPP` (riscv64).

- **x64.** The GDT gains user data (`0x1B`) and user code (`0x23`) in the order `sysret` needs. A trap from ring 3 runs `swapgs`, and the exit runs it again before `iretq`; `IA32_KERNEL_GS_BASE` holds 0 while the kernel runs. The three IST vectors (NMI, #DF, #MC) decide by reading `IA32_GS_BASE`, which is a kernel address only when it is the kernel's, because they can arrive between the exit's `swapgs` and its `iretq`. Every entry runs `clac` once SMAP is on, since user code can set RFLAGS.AC, which would let the kernel reach user pages; `iretq` brings the interrupted flags back.
- **arm64.** The lower-EL vectors save `SP_EL0` as the frame's sp and the exit restores it when SPSR says EL0. `SCTLR_EL1.SPAN` is cleared so every exception sets PAN again, and `UMA` is cleared so user code cannot mask interrupts. SP_EL1 is the top of the thread's kernel stack whenever it runs in user mode, because it entered user mode through the trap exit from there.
- **riscv64.** `sscratch` is 0 while a hart runs the kernel and its `CpuLocal` while it runs user code. The entry swaps it with `tp`: non-zero means user mode, and the entry saves the user's `sp` in `CpuLocal.UserStackScratch`, loads `CpuLocal.KernelStackTop`, and saves the user's `tp` from `sscratch`. From the kernel, `csrrw tp, sscratch, t0` restores `tp` and parks `t0` for the stack check in one step; before per-CPU data exists both are 0 and this still holds. The exit puts the `CpuLocal` back in `sscratch` and restores the user's `tp` when SPP is clear, and every entry clears `sstatus.SUM`. Entry.S zeroes `sscratch` on every hart.

A trap from user mode that is not an interrupt or a syscall kills its process ([User faults](#user-faults)); a trap from kernel mode still panics.

**Tests.** `UserTests` (`Core/Boot/UserScenarios.cs`, user code in `Hal/<Arch>/UserTest.S`, every architecture with `-smp 4`): `user-threads` creates two address spaces with four user threads each, data at the same virtual addresses in both, beside bursty kernel threads, pins each user thread to another CPU for 200 ms, and requires every thread to keep counting, see its own TLS register, keep every register it set, be preempted and run on at least two CPUs, and each space to hold its own pages; then destroys both. It runs twice and requires the same free-frame count after each round and no ASID in use. A read of a kernel address from user mode is one of `user-faults`' cases ([User faults](#user-faults)). `UserAddressSpaceTests` (host) covers the user range, the ASID pool, the kernel-half fill and copy, the keep-kernel-tables rule, `DestroyUserHalf` and the user leaf encodings; the page-table tests that share a `FramePool` now run in one collection, not in parallel.

## Syscalls

**ABI** (#28, plan §7, `src/Abi`). `SyscallNumber` and `Status` are compiled into the kernel (and later into user images) from the same files, so the two sides cannot drift. Every call plan §7 names has its number now; 0 is never a call. **Numbers are permanent** (plan §21): an assigned number never changes and is never reused, a new call takes the next number after the highest ever assigned (78 next, after `ProcessKill`, 77, in #56), and the gaps between the first groups stay unused. `SyscallNumberTests` (host) pins every assigned number and fails when one moves or a new one is not above the rest. Number, arguments and results:

| | Instruction | Number | Arguments | Status, value | Also clobbered |
|-|-|-|-|-|-|
| x64 | `syscall` | `rax` | `rdi, rsi, rdx, r10, r8, r9` | `rax`, `rdx` | `rcx`, `r11` (the instruction's) |
| arm64 | `svc #0` | `x8` | `x0`–`x5` | `x0`, `x1` | none |
| riscv64 | `ecall` | `a7` | `a0`–`a5` | `a0`, `a1` | none |

Every other register, FP/SIMD included, comes back as the caller left it: the entry saves the full trap frame, and the exit restores it with only the results changed, so no kernel value reaches user mode. Status values: 0 `Ok`, 1 `InvalidSyscall`, 2 `NotImplemented`, 3 `InvalidArgument`, 4 `InvalidAddress`.

**Entry** (`IHalSyscall`). arm64 `svc` from EL0 (ESR class 0x15) and riscv64 `ecall` from U-mode (scause 8) arrive through the trap entry; riscv64 moves `sepc` past the `ecall`. On x64, `X64Syscall.InitialiseCpu` sets EFER.SCE, STAR (SYSCALL to `0x08`/`0x10`, SYSRET to `0x1B`/`0x23`), LSTAR and SFMASK (TF, IF, DF, NT, AC) on every CPU. `dk_x64_syscall_entry` runs `swapgs`, parks the user's `rsp` in `CpuLocal.UserStackScratch`, moves to `CpuLocal.KernelStackTop`, and pushes what an interrupt from ring 3 would (SS, RSP, RFLAGS from `r11`, CS, RIP from `rcx`, error 0, vector 0x100), then joins the common trap path, which knows vector 0x100 has swapped already. The exit uses `sysretq` for a syscall frame whose rip is canonical in the user half, and `iretq` otherwise, so a changed frame cannot make `sysret` fault in ring 0 on the user's stack. Every decoder reports `TrapKind.Syscall`, and `TrapDispatcher` runs `SyscallDispatcher.Dispatch` with interrupts enabled (a call may yield or block), then honours a pending exit request.

**Dispatch** (`Core/Syscalls`). `SyscallTable.Clamp` turns any number at or above `SyscallNumber.Count` (2^63 and up included) into 0 with two arithmetic shifts and masks, so a mispredicted bounds check cannot carry an out-of-range number into the switch (Spectre v1). `SyscallCodeGenerationTests` reads the clamp from each kernel and fails on any conditional branch; written as a plain comparison, riscv64 compiles it to a branch (the test then fails) while x64 and arm64 use `cmov`/`csel`. Unknown numbers return `InvalidSyscall`, numbers plan §7 defines for later milestones `NotImplemented`. Implemented in M6:

- `DebugPrint(text, length)`: up to 512 bytes (`InvalidArgument` beyond), logged as `user <thread name>: <text>` with bytes outside printable ASCII shown as `?`.
- `ThreadExit(code)`: ends the thread; `Scheduler.Join` returns the code.
- `ProcessExit(code)` (73, #44): ends the caller's whole process. Its exit record is `Exited` with `code` (`Process.Kill`), every other thread leaves as from a kill (#40), and the calling thread exits. `ProcessExitStatus` reports `code`. The fuzzer never calls it.
- `Yield`.
- `ClockGet()` (76, #56): the kernel clock's monotonic nanoseconds since boot. It needs no capability: every architecture here already lets user mode read the CPU's counter. The runtime's public `Clock.MonotonicNanoseconds` wraps it.
- `ProcessKill(process)` (77, #56, needs `Manage`): ends another process as a fault does, its exit record `Killed` with the killed code, unless it has ended already. The caller's own process is refused (`InvalidArgument`): that is `ProcessExit`. The runtime's `ChildProcess.Kill` wraps it.
- `EndpointShut(endpoint, reason)` (78, #57, needs `Receive`): closes the endpoint now, so its queued threads and every later `Send`, `Call` and `Recv` complete with `reason`, which must be `DeviceRemoved` (14, new) or `PeerDied`. An endpoint closed because its last Receive capability went still gives `PeerDied`; closing one already closed changes nothing. The SDK shuts a removed device's endpoints with it.
- `KernelLogRead(root, info)` (79, #60, needs the hardware root with `Read`): copies the kernel's log ring (the last 64 KiB `KernelLog` wrote, `LogRing`, numbered by a running byte count) from `KernelLogInfo.Next` into the caller's buffer, skipping bytes already overwritten. `Start` and `Next` come back. Kernel lines carry kernel addresses, so only a holder Init chose may read them: Log, with a read-only copy of the root that cannot carve. Init's root now carries `Read` for that.
- `ProcessExitRecord(process, info)` (80, #60, needs `Manage`): how a process ended (`ExitRecordInfo`: exited, faulted or killed; its code; for a fault the trap's name, pc and address), for a supervisor's crash report. `ChildProcess` reads it before closing its capability (`EndKind`, `TrapName`, `FaultPc`, `FaultAddress`); Process passes it on (`IProcessService.ExitRecord`).
- `ProcessSetName(process, name, length)` (81, #125, needs `Manage`): 1–31 printable ASCII characters with no space, only before the process's first thread exists. Every thread made in it afterwards takes the name, so `DebugPrint` lines read `user <name>: …` and fault reports `process N (<name>) killed by a fault in thread <name>`. Before #125, every process made from user mode was called `process`. The runtime's loader names each program after its archive member (`ProgramLoader.DisplayName`), a driver package (`drivers/<name>/driver.elf`) after the package. Programs no longer print their own name before their messages.
- `ProcessThread(process, after, info)` (82, #61, needs `Manage`): a capability to the running thread with the lowest number above `after`, and that number (`ProcessThreadInfo`); `NotFound` past the last. A process's threads are numbered from 1 and a number is never used again, so a walk misses none and repeats none while threads come and go.
- `ProcessRead(process, address, buffer, length)` (83, #61, needs `Manage`): copies up to 4 KiB (`DebugLimits.MaxReadBytes`) of the process's memory; `InvalidAddress` when any of it is not mapped readable. `Manage` already suspends threads and sets their registers, so this gives its holder no new power over the process.
- `SerialRead(console, buffer, length, timeout)` (84, #149, needs a `SerialConsole` with `Read`): the bytes typed on the kernel's serial port, at most 512, waiting for the first at most `timeout` nanoseconds (0: for ever). The receive interrupt fills a 1 KiB ring; what does not fit is lost.
- `SerialWrite(console, buffer, length)` (85, #149, needs `Write`): at most 512 bytes on the port, unchanged. They do not enter the kernel's log ring.
- `FirmwareRegionAccess(regions, what, address, value)` (86, #63, needs a `FirmwareRegions` with `Read` or `Write`): one checked access for firmware's code ([firmware regions](#firmware-regions)). `what` holds the space (0 memory, 1 I/O ports, 2 PCI configuration), the bytes at bit 8 (1, 2, 4 or 8) and bit 16 to write.
- `FirmwareEvent(regions, operation)` (87, #66, needs a `FirmwareRegions` with `Write`): 1 gives the `IrqHandler` of the ACPI interrupt, 2 takes the lock shared with the firmware (`WouldBlock` while the firmware has it, `AlreadyExists` while another holder has), 3 gives it back and says whether the firmware waits for it. `NotImplemented` on a machine without them.
- `MachineStop(root, action, sleepType)` (88, #79, needs the hardware root with `Manage`): 1 turns the machine off, 2 restarts it. `sleepType` is `MachineSleepType`: what the firmware's `\_S5` gives, which only x64 needs. It returns only when it is refused.
- `RandomGet()` (74, #48): 64 bits from `KernelRandom` (SipHash-2-4 keyed at boot, over a counter, cycle-counter jitter and hardware randomness where there is any). It needs no capability: the output reveals neither the key nor any other caller's values. The runtime's loader uses it for each child's ASLR and `StartInfo.Random`.

**User memory** (`Core/Mm/UserCopy.cs`, `AddressSpace.CopyIn`/`CopyOut`). A copy checks the range against the user half, then translates each page through the caller's own tables under the address-space lock, requires a user page with Read (in) or Write (out), and copies through the direct map. The kernel never dereferences a user address, so SMAP and PAN stay on all the time and a bad pointer is `InvalidAddress`, never a fault. A copy out that fails part way has written the pages before the bad one.

**Tests.** `UserTests.SyscallsKeepTheCallersRegistersAndCheckEveryArgument` boots `user-syscalls` on every architecture. The user thread (`Hal/<Arch>/UserTest.S`, `user_syscalls`) fills every register the ABI keeps, calls `Yield`, checks them (0 changed) and exits with 42, which `Join` returns. Then `kernel-tests syscall-statuses` (C# since #114) prints `hello from user mode` and gets `InvalidSyscall` for number 9 and for 2^63, `NotImplemented` for `MemClone` (reserved for a POSIX subsystem; `Call` until #35 implemented it), `InvalidAddress` for a kernel, a null and an unmapped pointer, and `InvalidArgument` for 1000 bytes. On x64 its returns go through `sysretq`. A frame `ThreadSetState` or an exception reply changes (#41) returns through `iretq`, which `user-suspend` checks through `rcx`. The fallback for a non-canonical rip stays untested, since those calls refuse one. `SyscallBoundaryTests` (host) covers the clamp against a comparison over random numbers and `UserCopy` over a fake page walk: page crossings, write permission, null, kernel, unmapped, wrapping and kernel-only pages.

## User runtime, initrd and Init

**Init** (#30, `src/User/Subsystems/Init`) is safe C#: its `Main` prints `hello from user mode` through `Debug.Print`; with the argument `crash` it reads a field through a null reference instead (#31). Since #48 it then starts the Name subsystem from the initrd and stops it before returning 0 (see [Name subsystem and the user-mode loader](#name-subsystem-and-the-user-mode-loader)). It imports `src/User/Runtime/DotKernel.User.Runtime.props`, the user runtime (first cut decided 2026-12-17, extended in #42), which compiles into every user program:

- **Entry** (`Start.cs`). `_start` (`Runtime/<Arch>/Start.S`) copies 8 of the kernel's random bytes into `__security_cookie`, before any guarded function runs, and calls `dk_user_start`. That:
  1. checks the `StartInfo` (version 5: room for nine grants instead of five, #78);
  2. reads the image's TLS template (`ImageTls`);
  3. sets up the page heap and the main thread's record;
  4. runs `RuntimeStartup` over the program's own `__ReadyToRunHeader`;
  5. splits the argument string at spaces (`CommandLine`: an empty argv[0], as in C);
  6. calls `__managed__Main`, which ILC generates around the program's `Main` because user programs are compiled without `--nativelib` (`dk_ilc_compile_program`);
  7. ends the thread with Main's result through `ThreadExit`.

  For `Main(string[] args)`, `__managed__Main` calls the corlib's `StartupCodeHelpers.InitializeCommandLineArgs` and `GetMainMethodArguments` (ASCII; argv[0] left out, as in .NET).
- **Syscalls** (`Syscalls.cs`). A typed wrapper for every call the kernel implements, all through `dk_syscall6` (six argument registers in, the status and six result registers out). `Debug.Print`, and `Arguments.Are` to test the argument string without the heap.
- **The page heap** (`PageHeap.cs`, #42). It hands out runs of fresh read-write pages, each run one memory object (`MemCreate` + `MemMap`, so at most 65,536 pages), optionally with unmapped guard pages reserved below.
  - **Where:** the runtime's window `[2^(N-3), 2^(N-1) - 16 MiB)` (`src/Abi/UserLayout.cs`), which the kernel never uses, from a random page in its lower half. The randomness is the 8 bytes of `StartInfo.Random` the cookie leaves; N is `StartInfo.AddressBits`.
  - **Bookkeeping:** `AddressRanges` (released ranges sorted and coalesced, taken first fit, then a frontier) and `AllocationTable` (live allocations sorted by address). Both live in pages the heap maps for itself, and both are grown before any release that could need an entry.
  - **Freeing** closes the memory object, which unmaps the pages and has the kernel zero them. `Forget` drops an allocation whose object its owner already closed.
  - **Locking:** a futex lock (`Lock.cs`: 0 free, 1 held, 2 contended; no syscall when uncontended).
- **Objects** (`Allocation.cs`): `RhpNewFast` and the array helpers bump-allocate from 1 MiB page-heap chunks under a lock, and an object over half a chunk gets pages of its own. Nothing is freed until the GC (#43). Running out of memory ends the thread through `RuntimeFailure`.
- **Threads** (`Thread.cs`, #42).
  - **Memory:** `Thread.Start(delegate, stackBytes)` takes one page-heap allocation: a guard page, the stack (256 KiB by default), then the TLS block at the top. The block is laid out by `Core/Elf/TlsLayout` as the kernel lays out the main thread's, filled from the image's `PT_TLS`, and on x64 its control block holds its own address.
  - **Records:** each thread has a `ThreadRecord`, in page-sized blocks that never move. The record holds the stack bounds, the thread and memory handles, a state word, and the roots the GC will need: the start delegate, and the thread-static storage. A `.tbss` word in `Start.S`, read by `dk_current_thread_slot` with local-exec TLS, points each thread at its own record.
  - **Ending:** a thread ends in `dk_thread_finish`, which touches no memory but the state word. It closes the thread's own stack object, stores "finished", wakes joiners and calls `ThreadExit`. `Join`, or the next `Start` for an unjoined thread, closes the thread handle and forgets the range; a generation count keeps a late `Join` from waiting on a reused record.
  - **Other calls:** `Thread.Sleep` is a timed `FutexWait` on a private word, since the kernel's `Sleep` is `NotImplemented`.
  - **Process lifetime:** as in .NET with foreground threads, the process ends with its last thread, and its exit status is Main's.
- **Thread statics.** The corlib's `ThreadStatics` forwards to the runtime (`dk_inlined_thread_static_base`, `dk_thread_static_base`).
  - **x64 and arm64:** ILC keeps a 24-byte `tls_InlinedThreadStatics` slot in TLS (storage, next, type manager), reached through `R_X86_64_TLSGD` or `R_AARCH64_TLSDESC_*`, which lld relaxes to local-exec in the static PIE. The slow path allocates the thread's storage object (ReadyToRun section 202, entry 0) into the slot and records the slot as a root.
  - **riscv64:** ILC 11 emits no TLS and calls `GetThreadStaticBaseForType` on every access. The runtime keeps a per-thread `object[]` of storage objects by type index in the record.
- **Shared helpers.** The runtime helpers shared with the kernel: `Core/Rt`'s casting, interface dispatch, start-up, strings, throw and fail-fast, and `Hal/<Arch>/RuntimeStubs.S` (write barriers, `RhpInterfaceDispatch`), which hold nothing privileged. Their failures go through `RuntimeFailure`, which the kernel implements with `Panic` and the runtime with `Debug.Print` and `ThreadExit(255)`.

**The garbage collector** (#43, `src/User/Runtime/Gc/`; plan §2 M8). Non-moving mark-sweep, stopping only its own process. It replaced #42's bump allocator.
- **Heap** (`GcHeap`, pure, host-tested).
  - **Small objects:** 32 size classes from 16 to 8,192 bytes (`SizeClasses`), each with 256 KiB page-heap segments. A segment's mark bitmap is at its start and its blocks follow.
  - **Free blocks:** a free block's MethodTable word is 0, and its header word links the free list.
  - **Large objects** (more than 8 KiB) get page-heap allocations of their own.
  - **Lookup:** a sorted index of segments finds the object holding any address, interior addresses included, as conservative roots need.
  - **Allocation** (`Allocation.cs`) takes a block, zeroes it and sets the MethodTable (and length) under one lock, so the collector, which holds the same lock, never sees a half-made object.
- **Trigger:** 4 MiB allocated since the last collection, or as many bytes as were live after it, whichever is more. A refused page-heap allocation also collects once before giving up. So do `Thread.Start`, `PageBuffer.Allocate` and `Open`, and a thread's first IPC call (#160): what the heap no longer uses counts against the quota as much as the rest.
- **References in objects** (`GcDesc`): read from the GCDesc ILC puts before each MethodTable. Positive series hold (size, offset) pairs; the negative, repeating form, used for arrays of structs holding references, has items of two 32-bit half-words on a 64-bit target.
- **Stopping the world** (`Collector`). The allocating thread collects:
  1. It zeroes 8 KiB of stack below itself. Stale addresses left by returned frames otherwise sat in the collector's own unwritten slots and kept dead objects alive.
  2. It takes the thread-record lock and suspends every other running `Thread.Start` thread.
  3. It reads each one's registers. `ThreadGetState` now also reads a thread suspended while blocked in the kernel (#43, read-only). A thread whose wait ends just after `ThreadSuspend` returned is neither blocked nor stopped for a moment, so its state is retried until it can be read. Skipping it lost the main thread's roots.
  4. It marks conservatively from every register and every stack word from sp to the stack's top, and from the records' roots (start delegate, thread statics). It marks precisely from the image's GC static bases and every object in the frozen-object region (section 206). That region is objects one after another, then zero padding, and start-up checks it walks so.
  5. It sweeps, resumes the threads, and only then gives empty segments (beyond one per size class) and dead large objects back to the page heap, whose lock a stopped thread may hold.

  The collector's own callee-saved registers are written to its stack by `dk_gc_save_registers`.
- **Mark stack:** 8,192 entries, doubled after an overflow. An overflow is handled by rescanning marked objects, so marking needs no memory while threads are stopped.
- **Threads:** a thread marks its record "exiting" before `dk_thread_finish` closes its stack, and the main thread before `ThreadExit`. Neither is scanned after that. Threads made with raw `ThreadCreate` are unknown to the collector and must not hold heap references.
- **Not yet:** generations, concurrent marking, finalizers, weak references, pinning and per-thread allocation contexts.

**A kernel bug the collector found.** The GC stress test brought out a bug from #41:
- **#119:** `FutexWake` walked its chosen waiters after dropping the futex lock. A woken waiter that was already running could wait again and re-link itself, so wakes were lost and waiters cut off the list. The test program then hung in about one run in six, and a run that crashed in the kernel at the same time could have this as its cause. Chosen waiters are now woken under the lock without switching.

**The BCL subset** (#44, `src/Corlib`). User programs are written against the BCL's own names, invariant culture only:
- **Primitives:** `MinValue`, `MaxValue`, `Equals`, `CompareTo`, `IEquatable<T>`, `IComparable<T>`. `ToString` and `TryFormat` take `""`, `"D[n]"` and `"X[n]"`/`"x[n]"`. `Parse` and `TryParse` accept a string or a span, with `NumberStyles.HexNumber`. All of this is in `Internal.Runtime.Text.NumberFormatting`, which is pure and host-tested against the real BCL. `char` has ASCII and Latin-1 classification and case.
- **`string`:** ordinal equality and ordering (a culture-aware comparison acts as the ordinal one), `Substring`, `IndexOf`, `Trim`, `Replace`, `Split(char)`, padding, case, `Concat`, `Join` and `Format`. `GetHashCode` is SipHash-2-4 with a per-process key (`dk_string_hash_key`): the user runtime derives it from `StartInfo.Random` with SipHash (`HashKeys`), so two processes hash the same string differently.
- **String building:** `StringBuilder`, and `DefaultInterpolatedStringHandler` for `$"…{x,5:X4}…"`.
- **Spans and arrays:** `MemoryExtensions` (search, compare, trim) and `Array.Empty`, `Resize`, `IndexOf`, `Sort`, `Copy` and `Clear`.
- **Collections:** `List<T>`, `Dictionary<TKey,TValue>` (buckets and chained entries over prime sizes, as .NET's), `HashSet<T>`, `Queue<T>`, `Stack<T>` and their interfaces.
- **`Math`:** `Min` for `int` and `ulong`.
- **Comparers:** `EqualityComparer<T>.Default` and `Comparer<T>.Default`. ILC picks the concrete comparer per type (`ComparerIntrinsics`) by the names the corlib defines.
- **Delegates:** `Action` and `Func` up to four arguments, `Predicate` and `Comparison`.

**What ILC asks of a corlib once it has these.**
- Once `Object.Equals` exists, ILC injects `__GetFieldHelper` into every struct it cannot compare by bits, and into attributes. That needs `Internal.Runtime.MethodTable` with an intrinsic `Of<T>()`, `RawData`, `RuntimeHelpers.SetNextCallGenericContext` and `Object.m_pEEType` by those names. `ValueType.Equals` and `GetHashCode` use it: bytes where ILC says so, otherwise field by field.
- Delegates over shared generic code (a lambda in a generic method) need `Delegate.GetThunk`, which ILC overrides per delegate type. Delegates to interface methods need `InitializeClosedInstanceToInterface`, which resolves the method with `RhpDispatchResolve`.

**Failures.** There is no exception dispatch (decided 2026-12-18): `throw` is an unhandled failure and `catch` never runs, so the BCL offers `Try*` members. A failure with a reason (`FailFast.Because`, through `dk_fail`), a failed runtime helper, or a fail-fast prints its reason and ends the whole process with code 255 through `ProcessExit`, as an unhandled exception ends a .NET process. Before #44 only the failing thread ended.

**Not yet:** floating-point formatting and parsing, culture, multicast delegates, generic virtual methods, LINQ, and arrays as `IList<T>`. Spans over arrays of references are refused, since the corlib cannot check array covariance.

**Memory-safety tooling** (#45, plan P2).
- **Project kinds.** Every project compiled into an image sets `DotKernelKind`, and `src/Directory.Build.targets` applies it:
  - `Kernel`: unsafe allowed; the kernel analyzers DK0001–DK0006.
  - `TrustedCore` (the corlib, the user runtime) and `Test` (test programs): unsafe allowed; never signed.
  - `Subsystem`, `Driver`, `App` and `Library`: safe C# only. `AllowUnsafeBlocks` is false, they compile against `DotKernel.Corlib.Safe` and the runtime's public API, and the safe-code analyzer DK0007 applies.

  A project without a kind fails to build. Which analyzers apply comes from a global config per kind (`src/Analyzers/*.globalconfig`). It is passed as an `EditorConfigFiles` item, because Roslyn's own targets replace `GlobalAnalyzerConfigFiles`. Init is a `Subsystem`; `kernel-tests` and the syscall fuzzer are `Test`.
- **The runtime as an assembly.** `DotKernel.Runtime.dll` (`src/User/Runtime`) is compiled by ILC as a second input beside each program (`dk_ilc_compile_program`). Its safe API is public: `Thread` (with `Action`), `Debug.Print(string)`, `Arguments`, `Lock`. Raw syscalls and internals are visible only to the test programs (`InternalsVisibleTo`). A fixed-size buffer in another assembly needs `FixedBufferAttribute` in the corlib, which it now has.
- **`DotKernel.Corlib.Safe`** (`src/Corlib.Safe`): the corlib's own sources compiled with `SAFE_SURFACE`, as a reference-only assembly under the corlib's name. `SAFE_SURFACE` makes internal the `Unsafe` class and the span and string constructors from pointers. `SafetyTests` checks that no visible member has a pointer or function-pointer type and that no `Unsafe` or `Internal.*` type is visible.
- **DK0007** (`tools/Analyzers/SafeCodeAnalyzer.cs`): `unsafe` members, types and blocks; pointer and function-pointer types; `fixed`; and any use of `Unsafe` or `Internal.Runtime` types, in a safe kind.
- **The unsafe inventory** (`build/unsafe-inventory.txt`): every member of `src/Kernel`, `src/Corlib`, `src/User/Runtime` and `src/Abi` with unsafe code, and what: the `unsafe` modifier, unsafe blocks, `fixed`, pointer types, function pointers, address-of, `Unsafe` calls. It is read from syntax, one sorted line per member, with no line numbers. `UnsafeInventoryTests` (`tests/Analyzers`) fails when the code and the file differ. After review, `DK_UPDATE_UNSAFE_INVENTORY=1 dotnet test --project tests/Analyzers` rewrites the file.
- **Signing** (`tools/Sign`, `dk-sign`):
  - **Key:** ECDSA over P-384 with SHA-384 (decided 2026-12-18). The build key is made on first use in the user's local data directory (`~/.local/share/dotkernel/keys` on Linux; `DK_SIGNING_KEY_DIR` overrides it). The directory is mode 0700 and the private key 0600, and an existing key is never overwritten.
  - **What may be signed:** `sign` refuses any kind but a safe one, any module the compiler marked with `System.Security.UnverifiableCodeAttribute`, and any module that refers to `Unsafe` or `Internal.Runtime`. The compiler adds that attribute to every module compiled with unsafe enabled once the corlib defines it, which it now does.
  - **The record:** `<image>.sig` holds the format, the algorithm, the key's SHA-256 fingerprint, the name, the kind and the image's SHA-384, then an IEEE P1363 signature over those lines.
  - **The build:** `build/build.sh` signs each safe program (Init) and puts its `.sig` and `dotkernel-build.pub` in the initrd. ECDSA signatures are randomized, so a rebuilt initrd differs in those bytes. Nothing verifies on the device until driver loading (M11).

**Generated IPC** (#46, plan §8).
- **Declaring a service.** An interface marked `[IpcInterface(Protocol = p)]`, whose methods carry `[IpcMethod(id)]` and return `Status`, gets two generated classes beside it, from `tools/IpcGenerator`, which every user project kind loads:
  - `<Name>Proxy`, built on an `Endpoint`;
  - `<Name>Dispatcher`, which `IpcServer.Serve(endpoint, dispatcher)` runs.

  Parameters may be integers, `bool`, `char`, enums, `string`, `byte[]`, `ReadOnlySpan<byte>` (in only) and the handles `Endpoint`, `Notification` and `MemoryObject`, or `out` parameters of those. `Capability` (#56) carries any capability, for a service that passes it on unused (Process granting a child what its starter gave). The generator reports:
  - DK1001: another type;
  - DK1002: a method that does not return `Status`;
  - DK1003: a missing or repeated id;
  - DK1004: more than one message's worth of fixed arguments;
  - DK1005: a generic method or a `ref` parameter.
- **Wire format** (`DotKernel.Ipc.IpcWire`):
  - the label is `protocol << 16 | method`;
  - the arguments are one stream of words, the first 4 in registers and the rest in the caller's IPC buffer;
  - a string is its length then UTF-16 units 4 to a word, and bytes their length then 8 to a word;
  - handles go in capability slots, at most 4.

  The reply's label is the method's status, and its words are the `out` values.
- **Failures.** A request that would not fit is `InvalidArgument` without a call. An unknown protocol or method is answered `NotImplemented`. A request that does not decode, including an out-of-range value for a narrow type, is answered `InvalidArgument` and never reaches the implementation. A dead server gives the kernel's `PeerDied`. A reply the kernel refuses (a capability the server does not hold or cannot pass on) is replaced by one carrying only the kernel's status, and the proxy returns that status rather than `InvalidArgument` (#124). Before #124, `Serve` went back to receiving and the caller waited for ever. An `out` handle a method leaves unset travels as an empty slot.
- **Capabilities a server receives** (#123). The kernel puts every capability in a message into the server's table before `Serve` sees it. The implementation owns those its parameters received. `Serve` closes every other one before it replies: all of a call to another protocol or an unknown method, all of a request that does not decode, and any beyond what the method reads (`IpcReader.CapabilitiesRead`). Until #123 they stayed, so any client could fill a server's capability quota.
- **The library** is the runtime's public `DotKernel.Ipc` namespace: the handle structs, `IpcWriter` and `IpcReader` (plain structs of 132 words and 4 capability slots), `IpcClient`, `IpcServer` (with `CallerBadge`, the calling capability's badge) and `IIpcDispatcher`.
- **IPC buffers.** Each thread's IPC buffer is a page-heap page made at its first IPC call and freed when its record is reaped.
- **The ABI.** `Status` is now public in `src/Abi`.
- **The build.** ILC takes every assembly in a program's output directory except the corlib, so interface libraries compile into the image.
- **Large frames.** Two writers and readers in one frame exceed 0x3000 bytes, for which RyuJIT on x64 calls `RhpStackProbe` with the frame's lowest address in `r11` (`Runtime/X64/Start.S`). arm64 and riscv64 probe inline.

**x64 TLS offsets** (#117). lld resolves a local-exec offset on x64 as `-alignUp(p_memsz, p_align)`. `TlsLayout` therefore ends the data exactly that far below the thread pointer, which it aligns to at least 16. Until #117 it put the data at the block's start, up to 15 bytes lower, which went unseen only because Init's TLS was unused.

**Building it** (`build/build.sh`, `build/lib/link.sh`). Init's IL is compiled by ILC with the kernel's flags less `--nativelib` (#42), its assembly and `RuntimeStubs.S` assembled, and the objects linked by `ld.lld -pie --no-dynamic-linker -z text -z relro -z now -z noexecstack -z max-page-size=4096 -e _start` (riscv64 adds `--no-relax`, so nothing relies on `gp`). The result is `out/<arch>/user/init`, about 55 KB, whose only dynamic relocations are `R_*_RELATIVE` (66 on x64). `dk_build_initrd` packs it into `out/<arch>/initrd.tar` (ustar, owner 0, mode 0555, time 0, sorted names, so the same input gives the same bytes), and `limine.conf` loads that as the module with string `initrd`.

**The kernel's side.**

- `Initrd` (`Core/Boot`) finds the module through Limine's Module request and copies it into kernel frames before the boot-loader reclaim, as Limine's executable file must be; `TarArchive` reads it strictly (ustar magic and version, header checksums, octal fields, bounds; the archive ends at a zero block).
- `ElfImage` (`Core/Elf`, pure) accepts only what such a link produces: ELF64 little-endian `ET_DYN` for the architecture (`IHalContext.ElfRules`: `e_machine`, required and allowed `e_flags`, the RELATIVE type, the TLS variant), loadable segments in order and not sharing a page, page-congruent, never writable and executable, at most 8, spanning at most 1 GiB, the entry in executable code, only `R_*_RELATIVE` relocations with no symbol into 8 aligned bytes of a writable segment, a dynamic section of known tags ending in `DT_NULL`, at most one TLS template, RELRO inside the segments. `PT_INTERP`, `DT_NEEDED`, `DT_TEXTREL`, PLT relocations, an executable stack and unknown segment types are refused; `PT_RISCV_ATTRIBUTES` is accepted for RISC-V only. Every offset and size is checked against the file and against overflow first.
- `ElfLoader` maps each segment's pages with its permissions at the load base and fills them through the direct map (`AddressSpace.Fill`, which writes whatever the page's user permissions), applies the relocations, and leaves pages wholly inside RELRO read-only (rounded down at both ends, as glibc does). Then a 256 KiB stack with an unmapped guard page below it, the initial thread's TLS block below that guard (`TlsLayout`: x64 variant II with the control block's self pointer at `fs:0`; arm64 variant I with a 16-byte control block; riscv64 variant I with `tp` at the data), and the `StartInfo` (`src/Abi`: image base, stack bounds, thread pointer, 16 bytes from `KernelRandom`, the argument string) at the stack's top, whose address goes in the first argument register and becomes the stack pointer.
- `KernelRandom` (`Core/Security`): SipHash-2-4 keyed by two outputs drawn from the stack cookie's entropy (domain-separated), over a counter, counter jitter and a fresh hardware random value where the CPU has one.
- `Process` (`Core/Threading`): id (from 100), name, address space, main thread; its frames belong to `FrameOwner.Process(id)`.
- `InitProcess` (`Core/Boot`) runs after the test-scenario hook on every boot: through `UserProgram.Run` it loads `init` at a random base with a random stack top ([ASLR](#aslr-syscall-fuzzing-and-speculation)), logs `init: process 100, loaded at …, entry …, stack top …, <n> pages`, runs it, waits, destroys its address space and logs how it ended. A load that fails stops boot with `boot stopped: init: <reason>`.

**Tests.** `InitTests` boots the `init` scenario on every architecture with 1 and 4 CPUs, and checks the built `init` with `llvm-readelf` (`ET_DYN`, no interpreter, no writable and executable segment, only RELATIVE relocations). `InitLoaderTests` (host) parses a static PIE built by `PieImageBuilder`, refuses each of 35 broken variants with the expected reason, checks riscv64's float-ABI flags, survives 20,000 random corruptions of the headers and dynamic data with every accepted image still safe, reads ustar archives written by .NET's `TarWriter` and refuses malformed ones, and checks the TLS layout of each variant against lld's offsets.

**Runtime tests** (#42). `UserRuntimeTests` boots `user-runtime` on every architecture with 4 CPUs. `kernel-tests runtime alpha  beta` runs twice, with free frames equal after each round. It checks:
- `Main(string[] args)` gets `runtime`, `alpha` and `beta`;
- page-heap runs of 1, 300 and 768 pages are inside the window, disjoint, zeroed and writable; bad frees are refused; freed pages are unmapped; reused pages are fresh;
- 4 threads each count a `[ThreadStatic]` int and keep a `[ThreadStatic]` object, and see only their own, while the main thread's stay as set;
- 50 threads started and joined in turn give back every heap allocation and every byte charged, once the kernel's reaper has refunded earlier threads;
- 4 threads × 10,000 increments under `Lock` give the exact total; `Thread.Sleep(10)` returns.

Then `kernel-tests runtime-overflow` recurses on a thread until it hits its guard page, which must kill the process with a memory fault. `UserRuntimeTests` (host) covers `AddressRanges` (frontier, first fit, coalescing, a full list, 20,000 random steps with no overlap), `AllocationTable` and `CommandLine`.

**Generated IPC tests** (#46). `GeneratedIpcTests` boots `user-ipc-generated` on every architecture with 4 CPUs. `kernel-tests` serves `ITestService` through the generated dispatcher in one process and calls it through the generated proxy from another. It checks:
- every scalar kind at its limits;
- non-ASCII strings, byte arrays and spans, including empty ones;
- a notification passed and signalled;
- a method's own status;
- a 1,000-byte payload with the caller's badge;
- a 1,100-byte payload refused without a call;
- an unknown method and protocol refused, and a short request refused before the implementation;
- an unset `out` capability coming back empty, and a reply naming a handle the server does not hold coming back as `InvalidHandle` (#124);
- the server's capability count unchanged after calls carrying capabilities to another protocol, an unknown method, a short request, and a method that reads fewer than it is sent (#123);
- the call that ends the server, and the call after it, both ending with `PeerDied`.

`IpcGeneratorTests` (`tests/Analyzers`) report each DK100x rule. They also compile a service's generated code with the runtime's own pure IPC files and a loopback client, and check every kind of value comes back. `IpcWireTests` (host) cover labels, word counts and packing, and `IpcReaderTests` the capabilities a reader has read.

**BCL tests** (#44). `BclTests` boots `user-bcl` on every architecture with 4 CPUs:
- **`kernel-tests bcl`, twice, with no frames leaked:**
  - lists of int, string and a class: 10,000 items, sort, insert, remove, `RemoveAll` and enumeration;
  - dictionaries: 50,000 random int inserts and removes against a mirror array, 2,000 string keys, enum keys, and an `IEquatable` struct;
  - strings, `StringBuilder`, interpolation, `string.Format`;
  - parsing at every type's limits;
  - closures, `Func` and `Action` of up to four arguments, lambdas in generic methods, a method group;
  - `HashSet`, `Queue` and `Stack`.
- **`bcl-hash`, in two processes,** whose hashes must differ.
- **`exit-failure`:** a thread's missing-key failure ends its process with 255 while the main thread waits for ever.
- **`exit-code`:** a thread's `ProcessExit(7)` gives 7.

Host `BclTests` check `NumberFormatting` against the BCL's own output over 20,000 random values per width, with round trips, limits and malformed input, and the hash-key derivation.

**GC tests** (#43). `GcTests` boots, on every architecture with 4 CPUs:
- **`user-gc`:** `kernel-tests gc` runs twice, with no frames leaked. Lists held only by a blocked thread, a static, a static array and a thread static survive three collections and the garbage made between them. 16 MiB dropped falls out of the live count, and its blocks are reused. Dropped large objects go back to the page heap.
- **`user-gc-stress`:** 30 s. Four threads allocate trees, lists, arrays of references and of structs holding references, strings and large arrays (about 30 million objects on x64), checking them as they go. The collection count, and the committed size after each collection in the run's first and second halves, are reported. The run must hold every structure, run more than 10 collections, and keep the second half's peak within 1.5× the first's plus 256 KiB. On 2026-12-18 that was about 200 collections at a steady 3.25–3.75 MiB on each architecture.
- **`user-gc-stress-long`:** the same for 10 minutes, opt-in (`DK_GC_LONG=1`).

`ApiPrimitiveTests` adds two cases:
- **`user-suspend-stress`** (10 s): three raw threads wait on futexes with short timeouts, wake each other and churn memory objects, while a fourth suspends, reads and resumes them.
- **`user-kill-suspended`:** 20 processes killed while they suspend their own threads.

Host `GcTests` cover:
- every GCDesc shape;
- the size classes;
- allocation and interior lookup;
- marking through cycles, two series and both array forms;
- the overflow rescan and the larger stack after it;
- the sweep's return of empty segments and dead large objects after `ReleasePending`;
- the trigger.

## SDK, templates and dk

**What it is** (#47, plan §16; decided 2026-12-18, plan §21). The first cut of the developer experience, for apps and libraries outside the tree:
- **`DotKernel.Sdk`** (`sdk/DotKernel.Sdk`) is an MSBuild SDK package.
  - A project names it as `<Project Sdk="DotKernel.Sdk">`, with the version in `global.json`'s `msbuild-sdks`.
  - Over `Microsoft.NET.Sdk` it applies `src/Directory.Build.props`'s settings: no BCL, DotKernel's corlib.
  - It accepts the safe kinds only (`App`, `Library`, `Driver`, `Subsystem`), and sets `AllowUnsafeBlocks` to false after the project body, so a project cannot turn unsafe code back on.
  - It compiles against `ref/DotKernel.Corlib.dll` (the safe surface) and `ref/DotKernel.Runtime.dll`, with DK0007, the IPC generator and the safe analyzer config.
  - Every project also references `DotKernel.Interfaces`, `DotKernel.Crypto` (#108), and an `App` or `Library` `DotKernel.Api` (#126), from the package's `libraries/`; a `Driver` references `DotKernel.Drivers` (#61). They are copied beside the program, and `build.sh` compiles every assembly there in with it.
  - `dotnet build` gives IL. The native image comes from `dk image`; the plan's `-p:DkArch=all` inside MSBuild comes later.
- **`DotKernel.Sdk.Testing`** (`sdk/DotKernel.Sdk.Testing`, net11.0) is the host IPC layer.
  - It is the runtime's own pure IPC files (wire format, writer and reader, handles, attributes, `Status`) compiled against the BCL.
  - `IpcClient` hands each request to the dispatcher served on the endpoint, encoded and checked exactly as between processes.
  - `HostIpc.Serve(dispatcher, badge)`, `WithBadge` and `Stop` (after which calls give `PeerDied`), plus `IpcServer.CallerBadge`.
  - `Debug.Print` writes the console and keeps `Debug.Lines`.
  - It carries the IPC generator, so test projects get the proxies and dispatchers too.
  - Since #126 it compiles `DotKernel.Interfaces`' and `DotKernel.Api`'s sources too, with a host `InitialHandles`. `HostApi.Start(appName)` serves Name (over the real `NameRegistry`, so its ownership rules hold) and the Native API in-process, so `Names` and `NativeApi.WhoAmI` work in a unit test. `StartAnother` gives a second app of the same system, `Use` switches the test to it, and `Grant` fills a service slot. The slots follow the test's execution context, so tests running at once stay apart. `NativeApi.Log` and `Config` give `NotFound` there.
  - Since #61 it also has the hardware doubles of [Driver SDK](#driver-sdk): `HostMemory`, `HostIrq`, `HostRegisterBlock` and a simulated virtio-blk.
- **`DotKernel.Templates`** (`sdk/templates`) holds four templates:
  - **`dk-app`:** an `App` with `Main`, its logic in `Greeting.cs`, and a greeting service (`IGreeter`, `GreeterService`) it registers with Name, looks up and calls (#126); its host tests do the same through `HostApi`.
  - **`dk-library`:** a `Library` with an `[IpcInterface]` service.
  - **`dk-driver`** (#61): a `Driver` for QEMU's `edu` device. `Program.cs` holds the attributes and the `IDriver`; `FactorialDevice.cs` the logic, which its host tests run against a `HostRegisterBlock`. The manifest's driver name is made from the project's, in lower case with dashes.
  - **`dk-subsystem`** (#61): a `Subsystem` that serves an `[IpcInterface]` on its first capability and tells callers apart by badge. Nothing starts it by itself: Init decides which subsystems run and what they hold.

  Each comes with a `<Name>.Tests` xUnit project that compiles the project's sources (without a program's `Program.cs`) against the BCL and `DotKernel.Sdk.Testing`. Each template also writes:
  - a `global.json` naming the SDK version and the Microsoft.Testing.Platform runner;
  - with `--Feed DIR`, a `nuget.config` naming the package source.

  `--SdkVersion` picks another package version.
- **`dk`** (`tools/Dk`) is a .NET local tool:
  - install it with `dotnet new tool-manifest` and `dotnet tool install DotKernel.Dk --add-source <feed>`, then run `dotnet dk …`;
  - it finds the checkout from `--root`, then `DOTKERNEL_ROOT`, then the nearest directory above with `build/build.sh`;
  - `dk image` reads each app's `AssemblyName` with MSBuild and passes `DK_APPS="<name>=<dir> …"` to `build.sh`, which builds, compiles, links and signs each app like the in-tree programs and adds it to the initrd.

  Names must be letters, digits, `.`, `_` and `-`, and must not be an existing program. Directories must be full paths without spaces or `=`. `build.sh` checks the same again.

**Packing** (`build/pack.sh`):
- It builds what the SDK carries (`Corlib.Safe`, the runtime, the interfaces, the app API, cryptography, the driver framework, the analyzers and the IPC generator).
- It copies the templates into a temporary directory, writing in the package version and the tests' xUnit version from `tests/Directory.Packages.props`.
- It packs the four packages. The repository's `LICENSE` travels in each.

The tree's own projects keep `src/Directory.Build.targets` and never need the packages.

**Not yet:**
- An app in the initrd starts only when something starts it. Init starts programs from M8's Name and Native API work (#48, #49); until then the `user-app` test scenario runs the in-tree sample.
- `dk run` has no `--devices` yet.

**The in-tree sample** (`samples/HelloApp`, plan §16 "a `samples/` folder that CI builds"):
- It is built by `build.sh` into every initrd as `hello-app`, signed.
- The `user-app` scenario runs it with three arguments, and it prints them sorted.
- `samples/Directory.Build.*` import `src/`'s.

**Tests:**
- `DkCommandLineTests` (`tests/Analyzers`) cover `dk`'s parsing:
  - each refusal, and a name or directory that would reach the script unsafely;
  - the commands `--print` shows;
  - finding the checkout;
  - that every XML file under `sdk/` and `samples/` parses (an option such as `--app` in an XML comment breaks MSBuild).
- `SdkTests` (integration):
  - packs at a version of its own into a scratch source and restores into a scratch NuGet cache, reading the machine's cache as a source, so it needs no network and leaves the machine's NuGet state alone;
  - installs the templates into a scratch template store, then creates, builds and tests all four;
  - checks the built assemblies reference DotKernel's corlib and not the BCL, and carry no `UnverifiableCodeAttribute`;
  - gives the app code that uses `DotKernel.Crypto`, and a host test of it;
  - checks an `unsafe` method fails with CS0227 even with `AllowUnsafeBlocks` set in the project;
  - installs `dk` as a local tool, and checks the command it prints and a refusal.
- `HostApiTests` (`tests/Analyzers`): Name's ownership between two apps, tests running at once, ungranted services, a disposed app.
- `UserAppTests` boots `user-app` on every architecture.
- `user-bcl` covers arrays as `IEnumerable<T>` and `IList<T>`, and `InterfaceResolutionTests` covers an array's own map.

## Name subsystem and the user-mode loader

**Starting programs** (#48; decided 2026-12-19). Only Init is loaded by the kernel. Every other program is loaded by a loader in the user runtime, which the M9 Process subsystem will reuse.
- **The initrd for Init.** `UserProgram.RunWithInitrd` copies the initrd into a memory object owned by Init and charged to its quota (`Initrd.TryCopyFor`, `MemoryObject.Write`). Init gets it as its fourth initial handle, with Read only. Nothing else gets it.
- **`ProgramArchive`** (`Runtime/Processes`). `Open(memory)` sizes the object with `CapInfo`, reserves addresses in the runtime window (`PageHeap.Reserve`) and maps it read-only there. `TarArchive` finds members.
- **`ProgramArchive.Start(name, options, out child, out reason)`** loads a static PIE as the kernel's `ElfLoader` loads Init:
  - The checks, the layout and the error words are the kernel's own pure files, compiled into the runtime: `ElfImage`, `ElfLoadError`, `ElfLoadErrors`, `Aslr`, `TlsLayout`, `TarArchive` and `ElfRules`. `ElfRules.TryForMachine` holds each architecture's rules, which the HAL contexts now take from it, and the runtime finds its machine in its own ELF header (`e_machine` at `ImageBase`).
  - `RandomGet` places the image and the stack.
  - `ProcessCreate` uses the options' quota and an end notification. A child's CPU weight is carved from its creator's, so the default is 64 of Init's 1024.
  - **Image:** each segment's pages become memory objects, one per run with one protection (up to three per segment: before, inside and after RELRO). They are mapped read-write in one reserved range laid out like the image, filled, relocated, unmapped, and mapped into the child with their final protection.
  - **Stack and TLS:** a 256 KiB stack above an unmapped guard page and the TLS block below the guard, both read-write. `StartInfo` version 5 sits at the stack's top, with two more `RandomGet` values.
  - **Initial handles:** slot 0 is the child's process and slot 2 its main thread, then up to 5 grants (`ProgramOptions.Grant`, with at most the rights given, and without Transfer by default). Slot 1 is 0: `ProcessCreate` gives no Transfer right on the address space, and a process maps into its own space with 0.
  - **Then** `ThreadCreate` and `ThreadStart`.
  - **On failure** everything made is closed and `reason` gives the loader's words. The capabilities derived into the child are revoked first: a child that never ran but holds its own thread's capability would otherwise keep itself alive for ever.
- **`ChildProcess`** holds the child's process and thread capabilities, its end notification, and the memory objects of its image, stack and TLS. Closing one of those would take its pages from the child, so they are kept until the child has ended. `Wait(out code)` waits for the end, reads `ProcessExitStatus` and closes them all. A killed child's code is `KilledExitCode`.
- **Safe API.** `InitialHandles.Get(index)` reads the start handles. `Rights` is public in `src/Abi`, so safe code can say what it grants. `Endpoint` gains `GetRights`, `Narrow(rights)` and `Revoke`.
- **Process names.** `ProcessCreate` takes no name, so every process the loader starts logs as `user process: …`.
- **Not yet:** checking an image's signature before loading it (the P-384 verifier is M11).

**The Name subsystem** (`src/User/Subsystems/Name`, `name` in the initrd; decided 2026-12-18 and 2026-12-19). Safe C#, kind Subsystem, signed.
- **The contract** is `INameService` in `src/User/Interfaces` (`DotKernel.Interfaces`, kind Library), protocol `0x0001`:
  - `Register(name, endpoint)`;
  - `Lookup(name, out endpoint)`;
  - `Unregister(name)`.
- **Names** (`ServiceName.IsValid`): flat and dotted. 1 to 64 ASCII letters, digits, `.` and `-`, in parts that each start and end with a letter or digit. They are compared ordinally.
- **Ownership** (`NameRegistry`):
  - The caller is the badge of the Name capability its call came through, and Init gives each component its own badge.
  - The first registration of a name wins. Only that badge may replace or unregister it (`AlreadyExists`, `MissingRights`). Badge 0 owns nothing.
  - Anyone may look up.
  - Limits: 32 names per badge and 256 in all (`QuotaExceeded`).
- **Capabilities:**
  - A registered capability must be an endpoint with Send and Transfer. Name keeps it narrowed to exactly those, duplicating it when it carries more (which needs Duplicate) and refusing it otherwise (`MissingRights`, `WrongType`).
  - A lookup returns a copy of the stored capability, badged as the service chose.
  - Every capability Name does not keep is closed.
- **Statuses** for services, appended to `Status`: `NotFound` 12 and `AlreadyExists` 13. No syscall returns them.
- **Life.** Init creates Name's endpoint and grants it Receive only. Badged Send capabilities are made from Init's own. At the end of its run Init revokes its endpoint capability and closes it: the last Receive capability goes, Name's receive ends with `PeerDied` (or `InvalidHandle`, if the revocation came first), and Name prints `name: stopped` and returns 0. Init waits for it, closes what it held, and exits.

**IPC protocols.** Each `[IpcInterface]` has a number on the wire:

| Protocol | Interface | Where |
|---|---|---|
| `0x0001` | `INameService` | `src/User/Interfaces` |
| `0x0002` | `INativeApi` | `src/User/Interfaces` |
| `0x0003` | `IProcessService` | `src/User/Interfaces` |
| `0x0004` | `IInput` | `src/User/Interfaces` |
| `0x0005` | `ITime` | `src/User/Interfaces` |
| `0x0006` | `IConsole` | `src/User/Interfaces` |
| `0x0007` | `IConsoleDevice` | `src/User/Interfaces` |
| `0x0008` | `IDeviceManager` | `src/User/Interfaces` |
| `0x0009` | `IDriverControl` | `src/User/Interfaces` |
| `0x0100` | `IGreeter` | the `dk-library` template and `samples/GreeterApp` |
| `0x7E57` | `ITestService` | `kernel-tests` |
| `0x7E58` | `IEcho` | `name-tests` |
| `0x7E59` | `ITestDevice` | `test-driver` |
| `0x7E5A` | `IEduDevice` | `edu-driver` and `device-tests` (`tests/UserPrograms/Shared`) |

**Tests.**
- **Host:** `NameRegistryTests` and `ServiceNameTests` (ownership, badge 0, invalid names, the two limits, removal keeping the rest). `InitLoaderTests` check `ElfRules.TryForMachine` against each psABI and that every `ElfLoadError` has words. `AbiLayoutTests` pin the new statuses, and `SyscallNumberTests` pins `RandomGet`.
- **`user-memory`** checks `CapInfo`'s size of a memory object and two differing `RandomGet` values.
- **`NameSubsystemTests`** boots `dk.test-scenario=name` on every architecture with 4 CPUs. Init passes the argument `name-tests` and starts `name-tests` (`tests/UserPrograms/NameTests`) with two Name capabilities, badged 2 and 3, Send only. The program checks:
  - a lookup of an unknown name gives `NotFound`, and nine invalid names are refused;
  - A registers an endpoint the program serves `IEcho` on, from a second thread, and B looks it up and calls it through the generated proxy;
  - B can neither take nor remove the name;
  - A's full endpoint capability comes back from a lookup as Send and Transfer only, and still works;
  - a notification in the endpoint's place is refused with `WrongType`;
  - A's 33rd name is refused;
  - A removes its name, and the lookup after gives `NotFound`.

  Then every process ends with status 0.
- **`InitTests`** check that the plain `init` boot starts and stops Name.

## ApiNative and DotKernel.Api

**The subsystem note** (#49; decided 2026-12-19). Every user image `build.sh` links carries `.note.dotkernel.subsystem` (plan §2): owner `DotKernel`, type 1, descriptor `native` and its terminator. It comes from `src/User/Runtime/Common/SubsystemNote.S`, a data-only file that `dk_assemble_user` assembles for every architecture, and lld gives it a `PT_NOTE` segment.
- **Reading it.** `ElfImage` keeps up to 4 `PT_NOTE` segments, each inside the file (`BadNote` otherwise). `TryFindNote(owner, type)` walks their notes with every size checked against the segment.
- **Requiring it.** `ProgramOptions.RequiredSubsystem` makes the loader refuse an image whose note is missing or names another subsystem (`WrongSubsystem`). `SubsystemNote` holds the owner, the type and `Native`.
- **Who checks.** System components start without the check (Init's, and since #56 Process's for an empty `requiredSubsystem`); ApiNative asks Process for the `native` note on every app.

**Name identities** (#49). Name is the badge authority:
- **Ranges** (`NameBadges`): Init's badges are below 2^32. Name mints from 2^32 upwards. Bit 62 marks a **delegator**, which only Init gives out.
- **Minting.** `INameService.NewIdentity(out identity)` (method 4), for delegators only (`MissingRights`), returns a Send+Transfer capability with a badge no one else holds (`NameIdentities`). That badge owns the names registered through it.
- **Rights Name needs.** Init grants Name Receive, Send, Duplicate and Transfer on its unbadged endpoint, so it can make badged capabilities.
- **Closing after the reply.** Name must close its own copy of a minted capability once the reply has gone; the caller's copy, a child of it, stays. `IpcServer.ReleaseAfterReply(handle)` (at most 4 per call) makes `Serve` reply, close those, then receive, instead of `ReplyRecv`.

**The Native API subsystem** (`src/User/Subsystems/ApiNative`, `api-native` in the initrd; safe C#, Subsystem kind, signed). It serves `INativeApi` (protocol `0x0002`, `src/User/Interfaces`).
- **Who calls.** Init calls with badge 1 (`InitBadge`). Each app calls with the badge ApiNative minted on its own endpoint, from 2^32 upwards, which is also the app's id.
- **`StartApp(name, arguments, ended, out app)`:** Init and, for installed and built-in apps alike, the shell (`ShellBadge`, #78). Since #56 ApiNative starts the app through the Process subsystem (its third grant, Process badge 2), requiring the `native` note. Process carves the app's quota from its own: 16 MiB, 16 threads, 64 capabilities and CPU weight 32. Method 1, `UsePrograms`, went with #56: Process holds the programs. The app gets two initial handles, both Send only, which ApiNative moves to Process with the start:
  - 3: its own endpoint to ApiNative, badged with its id;
  - 4: a Name identity minted for it.

  A thread per app waits for Process to signal that it ended, reads its exit code from Process, records it and signals bit 1 of `ended`.
- **`AppExitStatus(app, out code)`:** Init only. `WouldBlock` while the app runs; the entry is forgotten once read.
- **`WhoAmI(out name)`:** any app, its own program name.
- **Bookkeeping.** `AppTable` holds at most 16 apps, under the runtime's `Lock`. Every capability a refused call brought is closed.
- **Life.** It prints `api-native: serving`, and `api-native: stopped` when Init closes its endpoint. Init starts it through Process with its own quota: 32 MiB, 64 threads, 256 capabilities and CPU weight 128.

**`DotKernel.Api`** (`src/User/Api`, kind Library) is the first cut of the native client library:
- `NativeApi.IsAvailable`, `NativeApi.WhoAmI` and the handle slots (`ApiHandle` 3, `NameHandle` 4);
- `Names.Register`, `Lookup` and `Unregister` through the app's identity.

It is not yet in the SDK packages.

**Boot.** Init:
1. starts Name and ApiNative;
2. moves a copy of the initrd to ApiNative;
3. starts `greeter-app` (`samples/GreeterApp`) through ApiNative, and waits for it;
4. stops ApiNative and then Name by revoking and closing their endpoints;
5. exits 0.

`greeter-app` serves `IGreeter` from a second thread and registers it as `sample.greeter` through `Names`. It then looks the name up, calls `Greet` through the generated proxy with its `WhoAmI` name, prints the greeting, and removes the name. This is M8's exit demo.

**Tests.**
- **`NativeApiTests`** on every architecture with 4 CPUs:
  - the plain `init` boot gives the whole sequence and every status 0;
  - under `name`, Init has ApiNative try `init.sig` (`InvalidArgument`) and `no-such-app` (`NotFound`);
  - every program in each initrd carries the `native` note (`llvm-readelf -n`).
- **`name-tests`** also checks that plain badges cannot mint and that a delegator's identity owns its names, holds a badge of its own, and cannot mint.
- **Host:** `NameIdentitiesTests`, `AppTableTests`, and `InitLoaderTests` for notes (found after another note; another owner, type or value; none; too long for its segment; a segment outside the file).

## Driver packages

**The format** (#50, plan §8.1; decided 2026-12-19). A driver is a Driver-kind program written against `DotKernel.Drivers` (`src/User/Sdk.Drivers`). Exactly one of its classes carries `[Driver(name, Version, Kind, Instances)]`. It may also carry:
- `[Provides(typeof(...))]`;
- match attributes (`MatchPci`, `MatchPciClass`, `MatchUsb`, `MatchUsbClass`, `MatchAcpi`, `MatchDeviceTree`, `MatchFileSystem`);
- `[BootStart]`;
- `[Requires(DriverResources...)]`.

The attributes have no behaviour; they are read only at build time.

**The manifest.** `dk-manifest` (`tools/DriverManifest`) reads the compiled DLL's attributes with System.Reflection.Metadata, so none of the driver's code runs, and writes `driver.manifest`:

```ini
name = test-driver
version = 0.1.0
abi = 1.0
kind = device
instances = shared
arch = riscv64
interfaces = ITestDevice
boot_start = true
match = dt:dotkernel,test-device
match = acpi:DKTE0001
match = pci:1af4:10ff
capabilities = mmio, irq
```

- **One `match` line per key.** A device-tree compatible holds commas, so `match` is the one key that repeats. The other lists are comma-separated.
- **`DriverManifest.TryParse` is strict:**
  - each other key appears once, and unknown keys are refused;
  - `name`, `version`, `abi`, `kind` and `arch` are required, and so is at least one match key;
  - filesystem drivers match only `fs:` keys, and others never;
  - each value is checked against its grammar (`pci:vvvv:dddd`, `pci-class:cc:ss:pp`, `usb:vvvv:pppp`, `usb-class:cc:ss:pp`, `acpi:` 7–8 of A–Z and 0–9, `dt:` 1–64 of a–z, 0–9 and `,._+-`, `fs:` 1–16 of a–z and 0–9, `fs-type:` a partition type, a GUID or two hexadecimal digits in lower case);
  - at most 16 KiB of text and 64 match keys.
- **Same rules everywhere.** `dk-manifest` writes nothing it would refuse to read. Compile time checks the same rules: DK2001 for a bad name or version, DK2002 for a malformed match value, DK2003 for a second `[Driver]` class, DK2004 for a `[Driver]` class outside a Driver-kind project.

**The ABI.** `DriverAbi` is `major.minor`, now `1.0`. A driver loads when its major equals the system's and its minor is no newer (`DriverAbi.Accepts`), since a minor version only adds methods. The Device subsystem (#51) applies it.

**Signing.** `dk-sign sign … --manifest <driver.manifest>` adds a `manifest-sha384` line to the record, so one ECDSA P-384 signature binds the ELF and its manifest. `verify` requires the manifest for such a record and refuses it for a record without one.

**The build.** For each Driver-kind program, `build.sh` writes `<name>.manifest` for the architecture being built and signs both files together. A driver that is not boot-start goes on the disk ([Drivers on the disk](#drivers-on-the-disk)). A boot-start driver goes into that architecture's initrd as `drivers/<name>/driver.elf`, `driver.elf.sig` and `driver.manifest`: the disk layout of plan §8.1 less the architecture folder. `dk_build_initrd` takes `<file>::<member>` for such paths, refusing absolute ones and `..`. `test-driver` (`tests/UserPrograms/TestDriver`) is the first package, and drives nothing.

**Tests.**
- **Host:** `DriverManifestTests` (the plan's example and a round trip, one refusal per rule, required keys, limits, filesystem drivers, the ABI check).
- **Tooling:** `DriverAttributeAnalyzerTests` (DK2001–DK2004), `ManifestReaderTests` (every attribute into the manifest; refusals of what cannot be described), and `SignerTests` (a signature binding a manifest).
- **Integration:** `DriverPackageTests` checks each architecture's initrd: the three members, a manifest naming that architecture and an accepted ABI, and a signature that verifies with the manifest and not without.

## Hardware access

**The hardware root** (#54, plan §7; decided 2026-12-19). One `HardwareRoot` object (type 11) stands for every device resource the kernel does not use itself. Init receives it as its fifth initial handle, with `Manage`, `Duplicate`, `Transfer` and `Revoke`, to pass on to Device (#51). Carving, DMA memory and MSIs each need `Manage` on it.

**Carving.** `HardwareCreate(root, kind, a, b, c)` (75) returns a new capability with `Duplicate`, `Transfer` and `Revoke`, plus:

| Kind | Arguments | Object (type) | Further rights |
|-|-|-|-|
| `Mmio` (1) | `a` physical base, `b` pages | `MmioRegion` (9) | `Read`; `Write` unless the range is ACPI reclaimable memory |
| `IoPorts` (2) | `a` first port, `b` count | `IoPortRange` (8) | `Read`, `Write`. x64 only: `NotImplemented` elsewhere |
| `Irq` (3) | `a` line, `b` 1 for level, `c` `IrqCarveFlags`: 1 active-low, 2 shared (#65), level-triggered lines only | `IrqHandler` (7) | `Bind` |
| `Device` (4, #53) | `a` requester id, `b` DMA pages, `c` MSIs (at most 32) | `DeviceGrant` (10) | `Manage` |
| `Firmware` (5, #52) | `a` 1 for the ACPI tables, 2 for the device tree, 3 the framebuffer's description, 4 the date at boot (#55) | `MemoryObject` (3), the kernel's copy | `Read`; move-only, like any memory object |
| `Regions` (7, #63) | none | `FirmwareRegions` (13), any number of them | `Read`, `Write` |

`HardwareRegistry` checks every carving against fixed tables and returns `MissingRights` when it refuses. `HardwareRules` (pure, host-tested) classifies an MMIO range against the boot memory map:
- refused: usable RAM, ACPI NVS, bad memory, boot-loader memory, the kernel and its modules, and malformed or wrapping ranges;
- read-only: ACPI reclaimable memory;
- allowed: reserved ranges, the framebuffer, and holes in the map.
- never carved, besides the kernel's own devices: on a device tree, the UART `/chosen` `stdout-path` names, where the firmware's console writes (#55).

The registry also refuses anything another capability holds until that object's last capability goes. That covers the kernel's own registers (every `KernelAddressSpace.MapDevice`), the ports the HAL names (`IHalCpu.TryGetKernelPorts`: on x64 the PICs, PIT, port 0x61, POST port 0x80, COM1, the QEMU exit port and the ACPI PM timer), lines the kernel has registered or another handler holds, and MSI numbers.

**Using them.**
- `MmioMap(region, address, flags)` (63, needs `Read`) maps the whole region at `address` in the caller's space: device memory, or write-combining with flags bit 0. Never executable; writable only with `Write`; mapped in one place at a time. `MmioRegion` derives from `MappedObject`, the base it shares with `MemoryObject` for an address space's list of mappings.
- `IoPortGrant(range)` (62, needs `Read` and `Write`) opens the range's ports to the caller.
- `DmaAlloc(root, pages, flags, info)` (64) makes physically contiguous zeroed memory, charged to the caller's quota, as a memory object with `Read`, `Write`, `Execute`, `Transfer` and `Revoke`. It writes the handle and physical address to `DmaInfo` (16 bytes). Flags bit 0 asks for memory below 4 GiB. `root` may be a `DeviceGrant` instead (#53): the pages also count against the grant until the memory object goes, and past its allowance the call is `QuotaExceeded`. The memory's capability is then the grant capability's child (#57), so revoking the grant takes it.
- `DmaSync(memory, offset, length, direction)` (65) does cache maintenance on contiguous memory before (`ToDevice`, 1) or after (`FromDevice`, 2) a device uses it: on arm64, `dc cvac` or `dc civac` over the lines, then `dsb sy`; on x64 and riscv64, a full barrier, since their DMA is coherent.
- `MsiConfigure(root, deviceId, info)` (66) allocates an MSI for the device with PCI requester id `deviceId` (with a `DeviceGrant` for `root`, #53: the grant's device whatever `deviceId` says, `QuotaExceeded` past its MSIs, and since #57 the handler's capability is the grant capability's child) and writes its `IrqHandler` handle, the address and the data to `MsiInfo` (24 bytes). The driver writes the address and data into the device's MSI capability and binds the handler like any other (`IrqBind`). An MSI is edge-triggered and never masked, so `IrqAck` does nothing for one. `NotImplemented` where the controller has none.

**Capabilities are the authority, not the object.** A mapping or a port grant lasts while the capability it was made through stays in the table it was made from. `KernelObject.CapabilityRemoved` and `CapabilityMoved` receive the capability's record. When it is closed, revoked or transferred, the region unmaps through a TLB shootdown, and the ports close in that process. So Device takes a driver's registers and ports away by revoking its capability. `MmioMap` and `IoPortGrant` note the record (`CapabilityTree.Locate`, which gives it as an identity only), map or open, then check that the record is still at that handle in the caller's table. A close or move that raced with them is caught by whichever of the two runs second.

**x86 I/O permission bitmap.** A process granted ports gets an 8 KiB bitmap: two kernel frames, every port closed at first. Each CPU's TSS holds a full bitmap and its terminating byte (stride 8,304 bytes; the boot CPU uses slot 0 of the same table). Switching to a user thread loads its process's bitmap through `HalCpu.SetIoPermissions`, which copies it only when the process id and generation differ from the CPU's last. A process with none gets an I/O map base past the TSS limit, so every port faults. Opening ports reaches other CPUs at the process's next switch onto them. Closing them ends with a TLB shootdown for the process's address space, and every CPU that serves it reloads its current process's bitmap, so a thread spinning in user mode on another CPU loses the ports before the close returns.

**MSIs** (`IHalIrq.TryAllocateMsi`, `FreeMsi`, `IsMsi`, `HasMsi`). `IrqHandler` allocates and frees them under one lock, so no controller's allocator needs its own.

| Architecture | Controller | Number | Address | Data |
|-|-|-|-|-|
| x64 | local APIC | 0x8000_0000 + vector | 0xFEE0_0000 \| APIC id << 12 (ids up to 255) | the vector |
| arm64 | GICv3 ITS | the LPI (8192–9215) | `GITS_TRANSLATER` | an event id of the device |
| arm64 | GICv2m frame | the frame's SPI | `MSI_SETSPI_NS` | the SPI's INTID |
| riscv64 | IMSIC (AIA) | 0x8000_0000 + identity | the allocating hart's S-mode interrupt file | the identity |

- **ITS** (`Hal/Arm64/GicIts.cs`). Found through the MADT (type 0xF) or `arm,gic-v3-its`. Its tables come from `PlatformAccess.AllocateFrames`, contiguous zeroed frames the kernel gives an interrupt controller for good:
  - LPI configuration (8 KiB: 14 INTID bits) and pending (64 KiB-aligned) tables for the boot CPU's redistributor;
  - a 4 KiB command queue;
  - the device table (flat, up to 16 frames) and collection table;
  - one 32-event ITT per device id, kept for that id once made.

  Collection 0 targets the boot CPU. An MSI is `MAPTI`, `INV` and `SYNC`; freeing it is `DISCARD` and `SYNC`. Each table asks for inner-shareable write-back memory, and falls back to non-cacheable where the GIC reads back non-shareable; CPU writes to the tables are cleaned to memory. The requester id is used as the device id unchanged: IORT and `msi-map` translation are not read yet. That holds on QEMU `virt`.
- **GICv2m** (`Hal/Arm64/GicV2m.cs`). Found through the MADT (type 0xD) or `arm,gic-v2m-frame`, with the frame's SPIs from the firmware or `MSI_TYPER`.
- **IMSIC.** Identities above the IPI's, up to `riscv,num-ids` (at most 2047), enabled in the allocating hart's file. No MSIs with the PLIC or APLIC direct delivery.

**Device grants** (#53; decided 2026-12-21). A driver never holds the root. Whoever does (Device, #51) carves a `DeviceGrant` for each device: its requester id, how many DMA pages and how many MSIs its driver may hold at once. Only one grant per requester id exists at a time (`HardwareRegistry`). Memory and MSIs made through a grant count against it until they go (`MemoryObject.AttachGrant`, `IrqHandler`), with an atomic count in the grant. `CapInfo` reports a region's pages, and a port range's first port and count, so a driver needs no other description of what it was given.

### Firmware regions

ACPI's bytecode names the hardware it wants, often registers a driver holds too (#63; decided 2026-12-22). So the ACPI subsystem holds none of it. It holds a `FirmwareRegions`, and the kernel checks and does each access (`Core/Hardware/FirmwareRegions.cs`; the rules are in `HardwareRules`, host-tested).

| Space | Allowed | Refused (`MissingRights`) |
|-|-|-|
| Memory | ACPI NVS, reserved ranges, addresses the memory map does not list; ACPI reclaimable memory for reading | usable RAM, boot-loader, kernel and bad memory, the framebuffer, the kernel's own registers, any page a capability holds |
| I/O ports (x64) | every other port, shared with whoever holds it; port 0x80 for POST codes | the ports the kernel drives; legacy DMA, the PICs, the PITs, the clock and CMOS, and the PCI configuration ports (the list ACPICA protects) |
| PCI configuration | any function in an MCFG window, shared with its driver | writes to the standard header (0x00 to 0x3F) except the interrupt line: it holds where the device is in memory, and its bus mastering |

- **PCI addresses** are segment << 28, bus << 20, device << 15, function << 12, and the register. `NotFound` when no window has the bus. A memory address inside a window keeps the PCI rules.
- **How the kernel reaches registers** (`Core/Mm/PhysicalAccess.cs`): each CPU has a page of kernel addresses after the device window. The register's page is mapped there uncached, for one access, with interrupts masked. Memory the firmware keeps is reached through the direct map, so that it is never mapped with two cache modes.
- **An address nothing answers at** faults on arm64 and riscv64. Every register access of the kernel is a one-instruction stub (`dk_mmio_read32` and the like). While such an access runs for firmware's code, the trap dispatcher makes a fault inside a stub return to the stub's caller (`PhysicalAccess.TryAbandon`, `IHalTrap.TryLeaveDeviceAccess`), and the call gives `InvalidAddress`. The same fault in the kernel's own accesses still panics. An error that arm64 hardware reports only later (SError, possible after a write) is not caught and stops the kernel. QEMU's x64 reads such an address as 0.
- **Known limit:** without an IOMMU, firmware's code can program a device's MSI or DMA registers and have the device write to memory.

**Runtime.** `DotKernel.User.Runtime.Ports` reads and writes 8, 16 and 32-bit ports (`Runtime/X64/Ports.S`, two macros); on arm64 and riscv64 the same entry points branch to a runtime failure. `Syscalls` wraps every call above.

**Tests.** `HardwareTests` (integration) boots the `hardware` scenario with QEMU's `edu` device (`dma_mask` widened to 64 bits) on x64, arm64 with GICv3 and with GICv2, and riscv64 with the IMSIC and with the PLIC. The kernel finds the PCI configuration window (MCFG, or `pci-host-ecam-generic`) and starts kernel-tests with the root. kernel-tests (`HardwareTests.cs`):
- maps bus 0, finds edu, enables it, carves and maps its BAR0, and checks its id and liveness registers and its factorial unit, waiting for the result itself (on QEMU 10.2.1 edu's status bit 0 cleared before the result was in, in 198 of 200 tries);
- takes three MSIs as notifications, or sees `NotImplemented` where there are none;
- has edu copy a pattern through DMA and back;
- checks that RAM, the kernel's registers, a taken or misaligned range, an unknown flag, a second mapping, and carving without the root or without `Manage` are refused;
- checks that closing the capability a mapping was made through unmaps it.

edu starts a DMA on a 100 ms timer of QEMU's virtual clock, and reading its registers while that timer is pending kept it from firing (QEMU 10.2), so the test looks only every 300 ms. A second run, `hardware-withdrawn`, has one thread read edu's registers while the main thread closes their capability: the reader must fault, and the main thread must never see them still reachable. `APortIsReachableOnlyOnceGranted` boots `user-ioports` on x64: granted CMOS ports read from user mode; a port never granted faults; and ports whose capability is closed while another thread reads them fault before the closing thread runs on. Without the shootdown that reader kept its ports. `InterruptTests` checks that arm64 finds its ITS or GICv2m frame from ACPI and from the device tree. `HardwareRulesTests` (host) covers the classification, and `AcpiTableTests` the MADT's MSI-frame and ITS entries.

## Least privilege

**Who decides what a process holds** (#59, plan §3 P1; decided 2026-12-21). Nothing is inherited: a program holds only what its starter grants it as initial handles.
- **Drivers:** Device grants what their signed `driver.manifest` declares (#51, #55).
- **Apps:** ApiNative grants what their signed app manifest declares and its policy allows.
- **Subsystems:** Init's code grants a fixed list, the list below.

At start, each subsystem logs `<name>: holds …` (`InitialHandles.Describe`: each grant's type and rights in slot order, `-` for an empty slot). `SubsystemTests` checks every line against the list; those of `storage`, `filesystem` and `network` are checked by their own tests.

| Subsystem | Holds, in slot order |
|-----------|----------------------|
| name | its endpoint (receive, send, duplicate, transfer) |
| process | its endpoint (receive) |
| api-native | its endpoint (receive, send, duplicate, transfer); Name as a delegator (send); Process with badge 2 (send) |
| log | its endpoint (receive, send, duplicate, transfer); the hardware root with Read only, for the kernel's log ring (#60); FileSystem as `/System/Logs` (send, #78) |
| config | its endpoint (receive, send, duplicate, transfer) (#60); FileSystem as `/System/Config` (send, #78) |
| input | its endpoint (receive); its Config section `system.input` (send, #60) |
| time | its endpoint (receive); Network to see and reach it (send), and its Config section (send), both for time servers (#89) |
| console | its endpoint (receive); Input as a subscriber (send); its Log writer `system.console` with the audit flag (send, #60); in a system that stays up, the kernel's serial port (read, write, #149) |
| shell | Console with badge 2 (send); Device as an admin (send); Time (send) (#149, only in a system that stays up); FileSystem to change all but `/System` and `/Apps` (#174), Package as an admin and ApiNative to start apps (send, #78); Power as an admin (send, #79); Network to see and reach it (send, #88) |
| power | its endpoint (receive); Device without a role (send); Init's notification (signal) (#79, only in a system that stays up) |
| package | its endpoint (receive); FileSystem as `/Apps` and as `/Data` (send); its Log writer `system.package` with the audit flag (send) (#78); FileSystem as `/System/Drivers` and Device as the one who brings drivers (send, #80). Init also gives it Console with the prompt role, by a call |
| network | its endpoint (receive); Device with the role that opens network cards (send); its Config section `system.network` (send) (#88) |
| deploy | Device without a role (send); Package with badge 3, only to pass on what comes on the line (send) (#78, only in a system that stays up) |
| device | its endpoint (receive, send, duplicate, transfer); Process with badge 4 (send); the hardware root (manage, duplicate); its Log writer `system.device` (driver delegator, reporter, auditor) and a Config driver delegator (send, #60); FileSystem as `/System/Drivers`, only to read (send, #80) |
| debug | an endpoint it receives faults on (receive, send, duplicate, transfer); Process with badge 5 (send); Device without a role (send) (#61, the `debug` scenario only) |

What arrives later by IPC is listed with each subsystem:
- Process's initrd copy (`UsePrograms`);
- Device's packages and services (`UsePackages`, `UseServices`);
- ApiNative's services (`UseServices`, below), FileSystem as `/Data` for apps' own directories (`UseFiles`, #74), Network to make apps' sessions (`UseNetwork`, #90), and Package for the programs of installed apps (`UsePackages`, #78);
- Package's key (`UseKey`, #78).

**The app manifest** (`<program>.manifest` beside the app in the initrd, `AppManifest`). `build.sh` writes one for **every** app from its project properties. Keys:

| Key | Values | Default | Project property |
|-----|--------|---------|------------------|
| `services` | `time`, `console`, `windows` (#95), comma-separated | none | `DotKernelServices` |
| `memory_mib` | 1–2^20 | 16 | `DotKernelMemoryMiB` |
| `threads` | 1–2^20 | 16 | `DotKernelThreads` |
| `capabilities` | 1–2^20 | 64 | `DotKernelCapabilities` |
| `restart` | `never`, `on-crash` | `never` | `DotKernelRestart` |
| `network` | `machine`, `local`, `internet`, comma-separated: with whom it may talk (#91) | none | `DotKernelNetwork` |
| `listen` | at most 8 of `tcp/<port>` and `udp/<port>`: where those may begin; needs `network` | none | `DotKernelListen` |

Any other key, an unknown service or a repeat is refused, so a typo never passes as a default.

**The policy** (`AppPolicy`, built into ApiNative).
- **Services:** an app may be granted only Time and Console (a client's capability) and Input (a subscriber's), and the network as far as its manifest and the owner allow (#91), besides its ApiNative endpoint and Name identity. The manifest cannot name a source or admin role, Device or Process.
- **Quota:** at most 64 MiB, 32 threads and 256 capabilities.
- **Refusal:** a manifest over the quota makes `StartApp` give `MissingRights`, logged as `api-native: <app> is refused by policy: …`.

**Integrity.**
- **Signing:** an app's signature covers its ELF and its manifest (`dk-sign sign … App <name> --manifest`), as a driver's does.
- **Verifying:** when ApiNative (Process badge 2, `IProcessService.ApiNativeBadge`) asks Process to start a program, Process first verifies `<program>.sig` with `dotkernel-build.pub` in user mode (`AppSignatures`, `DotKernel.Crypto`). The record must name the program and kind `App` (`DriverSignature.Failure(…, name, kind)`) and match both files. Otherwise the start is refused with `MissingRights`, logged as `process: refused to start <app>: …`.

**Delivery** (`INativeApi.UseServices(time, console)`, Init only, once). Init gives ApiNative capabilities with Duplicate, again after ApiNative restarts. An app's initial handles are:
1. its ApiNative endpoint;
2. its Name identity;
3. Time and Console, each a send-only copy if declared, or an empty slot. Windows are asked for ([Display](#display)). There was a service `input`, every key of the whole system; by the owner's decision (#95) no app gets that any more.

`ProgramOptions.GrantEmpty`, and the loader's acceptance of an empty grant, keep the later slots fixed. `NativeApi.Time`, `Console` and `Input` (`DotKernel.Api`) give a proxy, or `NotFound` for an empty slot.

**Tests** (`subsystems` scenario, every architecture).
- `policy-app` (`services = time`) checks from inside that it holds `endpoint(send) endpoint(send) endpoint(send) - -` and that Time works.
- `greedy-app` (`memory_mib = 1024`) is refused by policy.
- `tampered-app`, whose manifest `build.sh` widens after signing, is refused by Process.
- Host: `AppManifestTests`, the crypto name and kind check (`CryptoTests`).

## Log and Config

**Who writes** (#60, plan §14.2–14.3; decided 2026-12-21). Every component's supervisor mints its Log writer and Config section under a prefix, so no component writes as another:
- Init mints `system.<name>`;
- ApiNative mints `app.<name>`;
- Device mints `driver.<name>`.

`LogBadges` puts the roles in badge bits: system, app and driver delegator, reporter, auditor and reader. A minted writer's badge is Log's own number, plus any flags Init (the system delegator alone) gave it. The number stands for the name, so an app has the same one each time it starts (#154), and Log has room for 1,023 names. A restarted Log or Config numbers from its start time, so a badge an earlier instance minted names nothing.
- **Subsystems:** Init grants them at start. Process starts before Log, so it gets its writer by `IProcessService.UseLog`.
- **Apps:** `NativeApi.Log` and `NativeApi.Config` ask ApiNative (`INativeApi.Log`, `Config`). ApiNative gets its delegators by `UseLogAndConfig`.
- **Drivers:** `DeviceContext.Log` and `Config` (`ResourceKind.Service` 3 and 4) are minted once per driver and kept across restarts.

**Log** (`src/User/Subsystems/Log`, `ILog` 0x000B, `LogBook`; 8 MiB).
- **On disk** (#78, `LogDisk`), as text in `/System/Logs`:
  - `events-000001.log` and on: `time|level|stream|message`, the time in nanoseconds since the boot. A boot begins with `the log begins here`. A new file at 1 MiB, and the 8 newest stay. Written once a second. What was dropped from memory before it could be written is said in a line.
  - `audit-000001.log` and on, the 16 newest: each record after the SHA-256 of the hash before it and the record. A file's first line has the last hash of the file before. All that wait are written and flushed at once, with one flush (#173). The next boot checks the last file and goes on with its chain. When a record does not fit its hash, the file stays as it is, and the next file starts a new chain with a record that says so.
  - `crash-000001.txt` and on, the 32 newest: a crash report each.
  - In every line, control characters are escaped, so no message can pass for another line.
- **What the chain shows:** a record in the middle that was changed or removed. It does not show that somebody with the disk in their hands wrote all of it anew, or cut off its end: there is no secret in it.
- **Nobody waits for the disk** (`DiskThread`). Log and Config answer from memory, and one thread of each writes, because FileSystem, Storage and the disks' drivers log too. Each holds a capability to its own directory and to no other file (`ServiceRoles.LogFiles`, `ConfigFiles`).
- **The end:** Init has both write what they hold and then stop writing (`Finish`), before FileSystem flushes for the last time. It waits up to 30 s for each. What is logged after that is on the serial port alone.
- **Memory:** a ring of 2048 events (stream, level, time, message), numbered from 0. `Read` gives the oldest kept event when asked for a dropped one. Writing, reading, minting, auditing and crash reports each need their role.
- **Audit stream:** each record (`number|time|writer|message`) is chained with SHA-256 from 32 zero bytes. `VerifyAudit` recomputes the chain. Memory has room for 4,096 records; the oldest goes only when it is on disk, and otherwise a new one is refused. Auditors:
  - Process: app signature refusals;
  - ApiNative: policy refusals;
  - Device: drivers indexed, refused and loaded;
  - Console: the prompt's question and answer.
- **Crash reports:** Init, ApiNative and Device call `CrashReport(component, fault)` on every crash they see. The fault comes from `ProcessExitRecord`, e.g. `#PF page fault at pc 0x…, address 0x…`. Log records it at level `Crash`, with that stream's last 8 lines.
- **The kernel stream:** a thread reads the kernel ring every 100 ms (`KernelLogReader`, in the runtime) into the `kernel` stream, a line at a time. Debug prints reach it too, since they go through the kernel's log.

**Config** (`src/User/Subsystems/Config`, `IConfig` 0x000C, `ConfigStore`; 8 MiB).
- **Settings:** a section's settings come from its schema, the manifest lines `config.<key> = int|bool|string <default>`:
  - in an app's manifest, from `DotKernelSettings` (`;`-separated);
  - in a driver's manifest, from `[Setting(key, SettingKind, default)]`;
  - for a subsystem, in Init's code (Input's `keymap = string us`).

  Other lines are ignored, so a whole manifest can be passed. Minting a name again gives the same section.
- **Calls:** `Get`, and a typed `Set`; overrides are in effect at once and on disk shortly after. `Watch` signals bit 1 after a change. `SetFor(section, key, value)` is for Init (Settings later).
- **Another version** of a component brings its own schema (#78): its section then has those settings, and what was set stays where it fits.
- **On disk** (#78, `ConfigDisk`), in `/System/Config`: a section's overrides are in `<section>.a` and `<section>.b` (`TwoCopies`), each with a sequence number and a SHA-256 over all of it. The newest whole one counts, and a change is written over the other and flushed, so a loss of power leaves the old or the new values.
  - What was set before the volume was there wins over the disk. Watchers are signalled when the disk brings other values.
  - An override that the schema does not declare, or not with that type, is kept for the version that does.
  - Only a section whose name has small letters, digits, `-`, `_` and `.` alone has files, because FAT ignores case. Another's settings are forgotten when the system stops, which the log says.
- **First user:** Input reads its keymap at start and follows it.

**Sizing.** With Log and Config, Process's pool is now 320 MiB. Apps and drivers are carved from Process's pool, not ApiNative's or Device's, and Process's quota-shortfall message reports Process's own pool.

## Trusted prompt

**In text mode** (#60, plan §14.1; decided 2026-12-21). `IConsole.Prompt(question, out yes)` needs the prompt role (`ServiceRoles.Prompt`, bit 43). Init holds one; no app is given one.
- **The marker:** the prompt is framed by `TrustedPrompt.Frame`: inverse video (`ESC [7m`), `[ DotKernel trusted prompt ]`, normal video. Other sequences also give inverse video or move the cursor, so Console takes every control character but newline and tab out of every other write (`TrustedPrompt.Clean`, #149), and nothing else can draw it.
- **While it is up:** other writes are held back and written after, and keys reach only the prompt: `y` or `n`, then Enter; Backspace clears. The first Enter settles it, so the rest of a paste cannot change the answer (#149). It gives up after 120 s, answering no.
- **Who can answer:** whoever types on a keyboard Input has, or on the kernel's serial port (#149, the owner's choice).
- **Afterwards:** the question and answer go to the audit stream.

**Tests.** `LogConfigTests` (integration, `log-config`, every architecture) and Init's `LogConfigTests` check:
- `log-app`'s lines under `app.log-app` and its setting changed by Init;
- a wrong type refused, and minting refused outside a prefix or with flags;
- the audit stream (tampered-app, greedy-app, the prompt) and its chain;
- crash-app-plain's report quoting its last line;
- the kernel stream;
- Input's keymap following its setting;
- the prompt taking a typed `y` that no session sees, and the marker stripped from another write.

`LogConfigTests` (host) covers the ring, minting, the chain and tampering, crash reports, schemas and types, the marker, and the kernel ring's copy.

## Supervision

**The tree** (#58, plan §3 P3; decided 2026-12-21).
- **Init** supervises Name, Process, Log, Config, ApiNative, Input, Time, Console, Device and, in a normal boot, the shell (#149).
- **Device** supervises drivers (#51).
- **ApiNative** supervises apps.

All three use one policy, `RestartPolicy` (`DotKernel.Processes`): restart after 100 ms, doubling to 5 s, and give up after more than 5 crashes in a minute.

**Init.** Each subsystem has a watcher thread (`Supervised`), the one thing that waits for its end.
- **An end Init did not ask for** is logged (`<name> ended unexpectedly (killed)`). The subsystem is started again after the back-off on the endpoint Init created and still owns (`restarted <name>`). Clients' capabilities therefore stay valid. A call made while it is down waits for the new instance; only a call the dead instance had received ends with `PeerDied`.
- **Giving up** is logged (`<name> ended 6 times in a minute; running without it`) and the system runs on. `Revive` starts a given-up subsystem again with a fresh policy.
- **Stopping** sets a flag, revokes and closes the endpoint, then waits up to 30 s for the watcher to see the end.
- **State is rebuilt, not kept:**
  - Console's reader looks at its subscription every second, and subscribes again when a restarted Input no longer knows it.
  - Input numbers subscriptions from its start time, so a new instance never reuses an id an old subscriber holds; subscribers of one role share a badge.
  - After Time or Console restarts, Init calls `IDeviceManager.Refeed(feeds)` (Init only), and Device reloads the drivers whose manifests feed it ([Device subsystem](#device-subsystem)).
  - Before Device restarts, Init has Process end Device's drivers (`EndAllOf`), which hold hardware a new Device must carve again. The new Device then gets the packages, the services and the platform again.
  - ApiNative's apps are ended the same way before it restarts.
- **Nothing is kept from a start** (#152). IPC sends copies, so whoever makes a capability only to send it closes its own after the call. `Spawn` in Init closes what it was given, ApiNative closes what it made for an app, and its Log writer and Config section once it ends for good. Before that, ApiNative ran out of its 256 capabilities after 44 app starts. `CurrentProcess.CapabilitiesHeld` counts a process's own, and `SupervisionTests` checks that neither 64 app starts nor a restart of each subsystem leaves any behind.

**Core loss.** Process is never restarted: the programs it started outlive it, and a new Process could not take them back. Process ending, or Name being given up on, is core loss. Init logs `the core of the system is lost: <reason>; the machine must restart` and exits with `InitExit.CoreLoss` (3, `src/Abi/InitExit.cs`).
- **The kernel restarts the machine** when Init exits so, or is killed or faulted (`restarting the machine: <reason>`), through `KernelStop.Restart` and `IHalPlatform.Reset`:
  - x64: the FADT's reset register (q35: port 0xCF9, value 6), else the i8042's 0xFE;
  - arm64: PSCI `SYSTEM_RESET` through HVC or SMC, as the device tree's `/psci` `method` or the FADT's `ARM_BOOT_ARCH` says (`dk_psci_hvc`, `dk_psci_smc`);
  - riscv64: SBI System Reset, a cold reboot.

  If the reset returns, the kernel stops with the failure status. `run.sh` passes `-no-reboot`, so under QEMU a reset ends the run with status 0 (`Qemu.ResetExitCode`).
- **A normal boot ends when somebody stops the machine** (#149, [Turning the machine off](#turning-the-machine-off)). The kernel gives Init no argument, so after its start sequence Init starts the shell, logs `the system is up` and leaves the watchers to restart whatever ends. In a test boot (`dk.test-exit`) the kernel names the scenario, or gives `boot-test`, and Init stops everything and exits with 0. Only `shell-tests` stays up too.
- **A program that may exit** (`Supervised.MayExit`: the shell) and ends with status 0 is started again at once, without a crash report and without counting towards giving up.

**ApiNative.** An app's manifest is the `<program>.manifest` member beside it in the initrd.
- **Format:** `key = value` with `;` or `#` comments; only `restart = never | on-crash`, anything else refused (`AppManifest`). `build.sh` writes it from the project property `DotKernelRestart`.
- **Restarts:** an app that crashes (killed, or the runtime's failure code 255) is started again with the same arguments when its manifest says `on-crash`, under the policy. Init's notification fires only at its final end. A crash without the opt-in is logged and the app stays down.

**Tests.**
- **`SupervisionTests` (integration), every architecture:**
  - `supervision`: Init ends each subsystem and checks it through a capability made before. It also gives Time up and revives it, and checks `crash-app` (restart on crash) and `crash-app-plain` (not restarted).
  - `core-loss`: Init ends Process, and the machine restarts.
- **`InitTests`:** a crashing Init now restarts the machine.
- **Host:** `RestartPolicyTests` and `AppManifestTests`.

## Process, Input, Time and Console

**Who starts programs** (#56, plan §2; decided 2026-12-21). Init starts Name and the Process subsystem from its initrd copy, and hands Process a copy (`UsePrograms`). Everything else starts through Process: ApiNative and its apps, Input, Time, Console and the tests. Device will too (#51). Init starts each service with a copy of its endpoint holding Receive (and Transfer, so it can travel through Process), and stops it by revoking and closing its own. The services end in reverse order. A service with helper threads ends itself with `CurrentProcess.Exit`: returning from `Main` ends only the main thread.

**Process** (`src/User/Subsystems/Process`, `IProcessService` 0x0003). Its quota (all the memory Init has but 64 MiB, and 7,424 capabilities, since #78; 684 threads; CPU weight 896) is what every child's is carved from.
- **Callers by badge.** Init is 1; ApiNative is 2; `subsystem-tests` is 3. Each sees only the starts its badge made, under ids that name a slot and a generation. Apps never get a Process capability.
- **Calls.**
  - `Prepare(name, arguments, memory, threads, capabilities, weight, requiredSubsystem, out spawn)` gives `NotFound` for a missing program.
  - `Grant(spawn, Capability, rights)` adds up to 9 initial handles. Process grants the child a copy with at most those rights and closes its own after the start.
  - `Run(spawn, ended, out process)` starts it; the loader's refusals (a wrong subsystem note, not an ELF) come back as its status. A thread per child signals bit 1 of `ended` when it ends.
  - `ExitStatus(process, out code)` gives `WouldBlock` while it runs; the entry is forgotten once read.
  - `Kill(process)` ends a running child (`ProcessKill`), or discards a prepared start and its grants.
  - `EndAllOf(owner, out ended)` (Init only, #58) ends every program started by the caller with that badge, as before Init restarts Device (its drivers) or ApiNative (its apps). Their places in the table are free once they have ended, as nobody can ask how they did (#168).
  - `Manifest(name, out text)` (#58) gives `<name>.manifest` from the archive, or `NotFound`.
  - `UsePrompt`, `EnableDebugging`, `DebugApp`, `DebugOpen` and `DebugClose` (#61): see [Debug subsystem](#debug-subsystem).
- **Bookkeeping.** At most 64 entries.

**Roles** (`ServiceRoles`). On Input, Time and Console, the badge bits Init sets choose what a capability may do: `Source` (bit 40, feeds the subsystem), `Subscriber` (bit 41, reads it), `Admin` (bit 42, changes its settings).

**Input** (`src/User/Subsystems/Input`, `IInput` 0x0004; plan §9).
- **Sources** send `Key(code, down)`, `PointerMove`, `PointerAbsolute`, `Button` and `Wheel`. `KeyCode` is the USB HID usage id (keyboard page 0x07), so UsbHid passes codes through and Ps2 maps scan-code set 2 to them (#55).
- **`Keyboard`** counts held modifiers across sources (Shift, Control, Alt, AltGr as right Alt, Gui) and toggles Caps Lock and Num Lock on each press.
- **`Keymaps`** gives each key down its character, `us` or `uk` (`SetKeymap`, admin only):
  - UK differs from US on Shift+2 `"`, Shift+3 `£`, Shift+' `@`, \` and `¬`, the ISO `#`/`~` and `\`/`|` keys, and AltGr+4 `€`;
  - letters follow Shift exclusive-or Caps Lock;
  - Control with a letter gives its control character;
  - Alt and Gui give none.
- **`RepeatSchedule`** repeats the last key held down that gives a character: after 500 ms, then every 33 ms, as `KeyRepeat` events, with no burst when the repeat thread falls behind. That thread sleeps on `NotifyWait`'s timeout until the next repeat is due, and each key event wakes it.
- **`PointerAcceleration`** doubles relative motion past 4 units per event; absolute positions pass unchanged.
- **With a screen** only Display gets events ([Display](#display), #94).
- **Subscribers** call `Subscribe(ready)`, then `Next(…)` until `WouldBlock`. Each has an `EventQueue` of 256 events that drops its oldest when full and counts the drops (`Dropped`). Bit 1 of `ready` is signalled for each new event. At most 16 subscribers.

**Time** (`src/User/Subsystems/Time`, `ITime` 0x0005). `Monotonic` is `ClockGet`. `UtcNow` gives `WouldBlock` until a source calls `SetUtc` (a clock) or `SeedUtc` (a weak source such as the boot loader's date, ignored once a clock has set it, #142); `Source` says which. `WallClock` keeps UTC as an offset from monotonic time, so it never jumps unless set again, and refuses a time before boot. No time zones.
- **Time servers** (#89, `NetworkTime`, SNTP of RFC 5905 §14): a thread asks those that the networks name by DHCP, or instead those in the setting `time-servers` of `system.time`: names or addresses with spaces between them, or `none`. No others are ever asked, by the owner's decision: each learns the machine's address and when it is on. They are asked when they become known and then every four hours; without an answer after a minute, and less and less often. A server that refuses is not asked again until Time starts again.
- **What it believes:** answers are not authenticated, so a time server is only as good as the network. The question holds a random number and nothing else, goes out from a random port, and an answer has to bring the number back. The network moves a time that a hardware clock gave by a day at most, counted from that clock and not from the last step. A larger difference is refused and logged, and the clock stands. After the boot loader's date, or none, any time from 2026 on is taken.
- **Tests:** `NetworkTimeTests` and `SubsystemLogicTests` with a played network and clock; `NamesAndTimeTests` in the guest.

**Console** (`src/User/Subsystems/Console`, `IConsole` 0x0006).
- **Output.** `Write(text)` goes to every device attached with `AttachDevice(endpoint)` (admin only, at most 4), each serving `IConsoleDevice` (0x0007). A device that fails is dropped. With none attached, text goes through `DebugPrint`, which reaches the serial line. The screen is one more ([Display](#display), #94). In a system that stays up, the kernel's serial port counts as attached (#149).
- **Input.** Console subscribes to Input (Init gives it a Subscriber capability) and feeds each key's character to the foreground session's `LineEditor`: printable characters append, backspace removes, Enter ends the line, and a line stops at 256 characters. Typed characters are echoed to attached devices only, not to the debug-log fallback, which would print a line per key.
- **Serial typing** (#149). A thread waits in `SerialConsole.Read` and feeds what `SerialKeys` makes of the bytes to the same place as a key: CR, LF or CR LF is Enter, BS or DEL is Backspace, escape sequences are dropped whole.
- **Sessions.** `Open(ready, out session)` makes a session and puts it in the foreground (the last opened). `Read(session, out line)` takes a finished line, or gives `WouldBlock`; a session keeps 16 lines. `Close` ends it. The shell's badge (`IConsole.ShellBadge`) has one session: opening another replaces the one a crashed shell left.

**Tests.** `SubsystemTests` (integration) boots the `subsystems` scenario on every architecture: Init with `subsystem-tests`, which gets Process, Input with every role, Time as a source and without a role, and Console as admin.
- Process: starts itself as a child that signals a granted notification and exits with 3, kills a child that waits for ever, and is refused a missing program, a native program asked to run as posix, and a made-up id.
- Input: US and UK characters with Shift and AltGr, Caps Lock, repeat after the delay and none after the key is up, acceleration, an unknown keymap, and a queue of 300 events dropping 44.
- Time: monotonic time advances, UTC is unset until a source sets it and then follows monotonic time, and a capability without the role cannot set it.
- Console: a write through the debug log and through a test device; keys typed as a source become the line `hi` for a new session, echoed to the device.

`SubsystemLogicTests` (host) covers the keymaps, the keyboard state, repeat, acceleration, the queue, the wall clock and the line editor. The `name`, `NativeApiTests` and Init runs now go through Process unchanged.

## Display

The Display subsystem (`src/User/Subsystems/Display`, #94, plan §10) owns the screen, the keyboard and the mouse. Init starts it in a system that stays up and has a boot framebuffer, with 16 MiB of memory and 4 bytes for each pixel. It gets its endpoint, and Device, Input and Console each with `ServiceRoles.Display`. The test boots with a name of their own run without it, since their tests read the input and draw themselves; the shell's test boot has it.

**The screen.** `ScreenFollower` takes the first display that Device publishes, and again when Display, the driver or Device was started again. `Framebuffer` checks what the driver says against the memory it got, maps it write-combining and writes whole rows (`RegisterWindow.Write`, only for write-combining windows). It never reads the framebuffer. Formats of 16, 24 and 32 bits come from `PixelFormat`.

When the driver ends, its memory goes at once. Each row looks whether it is still there. A write in the short time between the two is a fault that ends Display, and Init starts it again.

**Drawing.** `Compositor` keeps the surfaces in their order, a back buffer with 32 bits per pixel in normal memory, and up to 16 areas of `Damage`. `Draw` puts only those areas together again, from the highest opaque surface that covers one, and copies them to the screen. The pointer is laid over each row on its way there. One thread draws (`Scene.Draw`): at most 60 times a second, and never more than half of the time, so on a slow machine those who write are not held up.

**The console's text.** `TextScreen` has a cell for each 8x16 letter of the Spleen font (`Font.cs`, BSD 2-Clause; every image has the licence as `EFI/BOOT/SPLEEN-LICENSE`). It understands newline, tab, backspace and the two sequences of the trusted prompt, and scrolls. Characters outside ASCII are question marks.

**Between Display and Console** (`ConsoleLink`):
- Display gives Console an endpoint that serves `IConsoleScreen` (0x0022) with `IConsole.UseScreen`. Console first writes its last 16 KiB of text there (`RecentText`), then everything it writes to its other devices. Display asks every second whether Console still has a screen, which one that was started again has not.
- Display passes each typed character on with `IConsole.Type`, in order. While a prompt is up (`IConsoleScreen.SetPrompting`) the console is above every window and gets all keys.
- Console serves with two threads, because a prompt keeps one waiting, and the keys that answer it come through the other. What is written during a prompt is held back up to 64 Ki characters; past that a write gives `QuotaExceeded`.

**Input goes to Display alone.** Init tells Input with `IInput.SetDisplay` when Display starts and when it has ended, and again when Input was started again. While it runs, only subscribers with `ServiceRoles.Display` get events, and what comes before it has subscribed is dropped, since it may be meant for a window. When it has ended, Console and the other subscribers get events again. Apps get what is typed into their windows.

**Windows** (#95). An app whose manifest has `services = windows` gets a session of its own, `IAppDisplay` (0x0023), from `INativeApi.Windows`; ApiNative asks Display for it (`IDisplay.OpenForApp`, 0x0021, `ServiceRoles.AppDisplay`) and says the app's number and name, so no app can pass for another (`AppScreens`). Nobody is asked, by the owner's decision.
- **Pictures.** `Present` moves a buffer of 32-bit pixels to Display and gives back the one it replaces in the same reply. Display copies out of it row by row; the app cannot reach it meanwhile. The first `Present` shows the window, and one with another size changes its size. When a picture is on the screen the window's notification gets `ShownBit`. Windows are always opaque: one that lets another shine through could mislead.
- **Limits** (`Desktop`): the size of the screen; 16 windows for an app and 64 in all; buffers of two screens for an app and eight in all, counted by what a buffer has and not by what is shown of it. Display's memory is 16 MiB and eleven screens.
- **Keys** go to the window with the focus, or to the console. The release and the repeats of a key go only where the press went; what is held when the focus changes is nobody's.
- **The focus** goes to a window that is clicked. A new window gets it when nobody has typed or clicked since its app got its session, or when its app has it already; otherwise it comes below the one that has it. When a window closes, another one of the same app gets it, or the console, never a stranger's.
- **The pointer's** events go to the window under it, and while a button is held to the one where it was pressed.
- **During a trusted prompt** the console is above all, and no window gets anything. The one with the focus hears `FocusLost` and afterwards `FocusGained`.
- **The end.** Every 250 ms Display takes away the windows of apps that have ended (`Sweep`).

`DotKernel.Api.Window` is the app's side: an array of pixels, `Show` for the part that changed, `Next` and `Wait` for events. It keeps the two buffers in step, and when Display was started again it opens the window anew with the last picture. In a host test, `HostApi.GrantWindows` gives the app a display of the test's.

**Tests.** `CompositorTests` compares the compositor with a model that draws everything again after each change; `DesktopTests` covers windows and `Window` against the real desktop; `TextScreenTests` covers the text, the formats and the text kept. `DriverTests` checks in the guest that only Display's role opens the framebuffer and that a second `Take` ends the first. `DisplayTests` uses the console on every architecture through QEMU's keyboard, mouse and screenshots, from which `ScreenText` reads the letters back: typing, the pointer, a trusted prompt, and all again after the driver, Console, Display and Input were killed; and with `window-app` two windows, their order and keys, the prompt above them, an app that ends, and a Display that was killed under a window. `device-tests pointer` beside the shell says when an event reaches a subscriber without the role.

## Gui toolkit

`DotKernel.Gui` (#96, `src/User/Gui`, safe C#, in the SDK) is what apps draw and build windows with. It runs in the app with the app's rights and is no boundary: the system trusts nothing that it draws.

**Drawing.** `Canvas` draws into `Window.Pixels`: fills, lines, frames, round corners, pictures with alpha and text, all inside a clip that only gets smaller. Colours are 0xAARRGGBB. There is no floating point in the corlib, so all of it is in whole numbers. Painting allocates nothing once the characters in use are known.

**Fonts.**
- `TrueTypeFont` reads `glyf` (simple and composite), `cmap` 4 and 12, `hmtx` and `kern`. `OutlineRaster` works out how much of each pixel an outline covers. Hinting, `GPOS` and `GSUB` are not read, so scripts that need shaping are not laid out properly. Widths are whole pixels.
- `BitmapFont` reads PSF 1 and 2.
- A font file is not trusted. Reading outside a table gives 0, and a character has at most 10,000 points, 64 parts and 1024 pixels on a side; one beyond that is empty.
- **Where they come from:** DejaVu 2.37, pinned in `build/fonts.env`. `build/lib/fonts.sh` downloads the release into `.cache/fonts/<version>/`, checks its SHA-256 on every build, and writes `out/fonts`. When pinned, both fonts were the same files as in the npm package `dejavu-fonts-ttf` 2.37.3. To take a newer one, change the file and compare in the same way. The licence is on every image as `DEJAVU-LICENSE`.
- **How an app gets one:** Init reads both from the initrd and gives them to ApiNative (`INativeApi.UseFont`) on a machine with a screen. `INativeApi.Font` moves a copy to the app, which pays for it; one that cannot gets `QuotaExceeded`. Nothing is shared, so no app can change what another one reads.

**Widgets.** A `Widget` says how large it would like to be (`Measure`), is placed (`Place`), and paints itself. `Surface` has the tree, the focus, what is open above the rest, and the area to paint again. `GuiWindow` has the loop. There are `Label`, `Button`, `TextBox`, `ListBox`, `ScrollView`, `MenuBar`, `FileDialog`, and the layouts `Stack` and `Grid`.
- All work without a mouse: Tab and Shift+Tab, Enter and Space, the arrows, Escape, F10 for menus, and Control with a letter for a menu's shortcut.
- `FileDialog` shows one directory that the app has open and those in it, and gives a path; it opens nothing. With `NativeApi.Data` that is the app's own directory. Files elsewhere are #186.
- `Theme` has the colours, fonts and sizes. `Theme.Light` and `Theme.Dark` are there, and `Surface.Theme` can be set at any time.
- All of a window is for one thread.

**Tests.** `CanvasTests`, `FontTests` (outlines of known area, every character of both fonts, damaged files), `WidgetTests` and `GuiWindowTests` on the host; `HostApi.GrantFont` gives an app a font there. `GuiTests` uses `gui-app` by keyboard and mouse on every architecture.

## Shell

**What it is** (#149). `src/User/Subsystems/Shell`, safe C#, started by Init in a normal boot. `build/run.sh --arch <arch>` ends at its `dk> ` prompt in the terminal.

| Command | What it does |
|---------|--------------|
| `help` | lists the commands |
| `devices` | the device tree (`NodeAt`): each node's first match key, its driver or `-`, its published name |
| `power` | what the ACPI drivers publish (#67): batteries, adapters, buttons, lids, thermal zones |
| `time` | UTC, and whether it is from the machine's clock, the network (#89) or the boot loader |
| `net` | the network interfaces with their addresses, the ways out (#88), and the servers that the networks name (#89) |
| `net apps` | which apps that run or are installed may use the network, and how (#91) |
| `net block <app>` | takes the network from an app at once and for good, with all that it has open |
| `net unblock <app>` | gives it back; the owner is asked again before others can connect to it |
| `fetch <address> [file]` | gets a file over HTTPS or HTTP (#93) and shows it as `cat` does, or saves it; replaces nothing |
| `trust list` | the authorities whose certificates apps believe (#93), with their numbers and what the owner changed |
| `trust add <file>` | adds one from a file with its certificate |
| `trust remove`, `trust restore <number>` | takes one away or gives it back, by the start of its number |
| `ping <name>` | asks a machine, by name (#89) or address, for an answer four times, over IPv4 or IPv6 |
| `drv list` | the drivers, and which run |
| `drv load`, `unload`, `reload <driver>` | asks Device; it acts after the call returns. `reload` reads a driver that is not the initrd's from the disk again (#80) |
| `drv install <file>` | installs a driver from a `.dkpkg` file (#80); one that runs goes on in its old version until `drv reload` |
| `drv kill <driver>` | ends the driver as a crash would; Device restarts it |
| `drv eject <device>` | has a device, by its name in `devices`, made ready to be taken out (#72); waits, and says whether it can be |
| `pkg list` | the installed apps, each with its version and the one it can go back to (#78) |
| `pkg install <file>` | installs or updates an app from a `.dkpkg` file on any volume |
| `pkg install <name>` | installs an app or a driver from the first repository that has it (#92) |
| `pkg available` | what the repositories have, and what of it is installed |
| `pkg update` | installs what is newer in the repositories |
| `pkg repo list`, `add`, `remove <address>` | the repositories, each a directory over HTTPS |
| `pkg rollback <app>` | makes the version before current again |
| `pkg uninstall <app>` | asks whether the app's data goes too; only `yes` and `no` remove the app |
| `run <app> [arguments]` | starts an app of the initrd's or an installed one, and says later how it ended |
| `ls [directory]` | names, sizes and times (#174); `/` without a directory |
| `cat <file>` | shows a file as text; every byte that is not printable ASCII, a tab or a line end is a `?`, so that a file cannot control the terminal |
| `cp <file> <to>` | copies a file, also to another disk; replaces nothing, and removes a copy that failed |
| `mv <name> <to>` | moves or renames; between disks only a file, whose old copy goes once the new one is on its disk |
| `rm <name>`, `mkdir <directory>` | removes a file or an empty directory; makes one |
| `append <file> <text>` | adds a line, and makes the file when it is missing |
| `shutdown`, `restart` | has Power end everything in order and turn the machine off, or start it again (#79) |
| `exit` | ends the shell; Init starts a new one. Apps that it started go on, and nobody says any more how they ended (#185) |

**Files** (#174; `FileCommands`). A path begins at `/`, and goes in double quotes when it has spaces. A target that is a directory keeps the file's name. What a command changed is flushed before it says so. The shell may change everything but `/System` and `/Apps` (the owner's choice, 2026-12-27), which only their subsystems change. FileSystem enforces that by the shell's role, `ServiceRoles.FileEditor`: it holds for what is opened through the shell's sessions too, and for a second name that a volume has for a directory, such as FAT's short names.

**Fetching** (#93). The shell starts the app `fetch` (`src/User/Apps/Fetch`), so what a server sends is read by a program that has only the network, the console, the time and a directory of its own. It keeps the file in `/Data/fetch`, and the shell moves it. An address without `https://` or `http://` is taken for HTTPS. A server may send it on to another address, but not from HTTPS to HTTP.

**The serial port.** Init carves the port the kernel logs to from the hardware root (`HardwareCreate(root, Serial)`, once; object type `SerialConsole`) and gives it to Console alone. The receive interrupt is off until then, so a test boot never turns it on. The kernel keeps logging to the same port:
- a log line that arrives in the middle of a written line starts on a new line, and can so split a prompt or an answer;
- it does not draw the prompt again.

**Who can use it.** There are no user accounts yet. Whoever is at the serial line or the keyboard can manage drivers, read every file, change those outside `/System` and `/Apps` (apps' own in `/Data` too), and answer the trusted prompt. No app holds Device's admin role.

**When Console restarts,** the shell sees within a second that its session is gone, and opens a new one.

**Tests.**
- `ShellTests` (integration, the `shell` scenario, every architecture) types on the serial line: each command, a driver killed and restarted, pasted text (#151), the shell ended twice, and Console killed. On x64 it also types on the PS/2 keyboard before and after `drv kill ps2`.
- `ShellTests` (analyzers) runs the commands against fakes, the tree with missing and circular parents, and dates against .NET's calendar. `SubsystemLogicTests` (host) covers `SerialKeys`.
- `FileCommandTests` and `RoleTests` (host, #174) run the file commands and the role through FileSystem over memory: every refusal, full disks, and each driver call failing in turn. `ShellFileTests` (every architecture) types them at the normal image, on the system volume and a second FAT32 disk; after `shutdown`, `fsck.fat` finds both clean and every byte is there.
- No test answers the trusted prompt from the serial line.

## ACPI subsystem

**`acpi`** (`src/User/Subsystems/Acpi`, `IAcpi` 0x000E; plan §15, #62) interprets the firmware's AML in a process of its own, in safe C#. Init starts it through Process and supervises it, on machines with ACPI tables only: `HardwareRoot.CopyFirmware` decides. So it runs on x64 and on arm64 with ACPI, not on riscv64 or with a device tree.
- **What it holds:** its endpoint to receive on, a second one where devices' drivers ask (#67), and the kernel's read-only copy of the tables, which Init moves to it with `UseTables`. It holds no hardware, only a `FirmwareRegions` for the kernel's checked accesses ([firmware regions](#firmware-regions)).
- **Start-up.** `UseTables` returns at once. A thread with a 4 MiB stack loads the DSDT, the SSDTs and the PSDTs, then runs `\_INI`, `\_SB._INI`, `_REG` for PCI configuration space, and each present device's `_STA` and `_INI`. The boot does not wait for it. `Summary` gives the device and problem counts, or `WouldBlock` until then. The log names each part that failed, at most 64 lines, with unprintable characters replaced.
- **On QEMU:** x64 loads 40 devices with 4 CPUs. One method fails, the HPET's `_STA`, which reads the timer the kernel owns. arm64 loads 51 without a problem. Both take under 40 ms.

**The interpreter** (`Acpi/Aml`) makes no system call; `IAmlHost` gives it time, sleep, region access, firmware tables, `Notify` and log lines. The host tests use a simulated one. It walks the bytecode by recursive descent, without a parse tree. The behaviour follows ACPICA 20260930 where the specification leaves room; the rules are in `research/index.md`.
- **One evaluation at a time.** `Enter` and `Leave` are the gate; an evaluation lets go of it while it sleeps or waits for a mutex or event. A method in which two evaluations clash over a name becomes serialized, as in ACPICA.
- **Integers** have 32 bits when the DSDT's revision is below 2.
- **`_OSI`** says yes to the Windows versions up to "Windows 2022" and to "Extended Address Space Descriptor", and no to anything else, "Linux" included.
- **A table's own code** goes on after an error: the term that failed is passed over and reported, so one bad device does not cost the machine the rest. Loading stops where the end of the bad term cannot be known.
- **Regions in a table's own code** are placed when first used, and the rest before the first `_INI`, as in ACPICA: what a region's place is made from cannot move it later. A region may reach past the last address; an access there fails.
- **References.** A name whose object has no value, such as a device, gives the object itself, which is not what `RefOf` gives: only `RefOf`'s result makes an argument pass a store on. `RefOf (Arg0)` refers to the argument, and `DerefOf` goes one step.
- **Results.** `ToInteger` and the other converting operators, `FromBCD` and `ToBCD` give a named target the result's type. All other operators convert to the target's.
- **A bank or index too large for its register** fails the access; cut to fit, it would select another register.
- **Sync levels.** A serialized method puts the level back when it ends, even if it leaves a mutex taken, as ACPICA does. Firmware has such methods, and calls others before the release.
- **A `PCI_Config` region's function** (#63) is worked out at its first use, as in ACPICA: the host bridge's `_SEG` and `_BBN`, then the `_ADR` of each device on the way down, with the bus behind a bridge read from the bridge.
- **Accesses** (`AmlRegionAccess`): one that is not aligned goes byte by byte. A refused memory or PCI access fails the evaluation. A refused port reads as 0 and drops what is written, as in ACPICA, since firmware writes debug codes in methods that matter. The log names each refusal.
- **No handler yet:** CMOS, SMBus, GPIO and serial-bus regions.
- **`Load`** always loads under the root. `Unload` takes the name the `Load` stored its result to.
- **Not there:** a method cannot be called in a table's own code before the table declares it, since its argument count is not known.

**The Embedded Controller** (#64, `Acpi/EmbeddedControl`), which laptops have for the battery, lid, keys and fans.
- **Finding it.** The first present device with the id `PNP0C09` and two ports in its `_CRS` (data, then command/status); failing that, the ECDT table, whose registers may be in memory. A status register that reads 0xFF means that nothing is there. One controller is supported, and the log names any other.
- **Start.** After the tables are loaded and before the first `_INI`. Then `_REG` runs for its space, also for the controller itself when it declares no region.
- **Accesses** go a byte at a time through the kernel's checked accesses, with the interpreter's gate held, so commands never mix. Each step waits 500 ms at most, the first millisecond busy. A byte left over from a command that timed out is thrown away before the next one. After three time-outs in a row every access fails at once for 10 s.
- **Events.** The controller's `_GPE` (or the ECDT) names the platform event that says it has some. The subsystem then asks for each and runs `_Qxx`, at most 16 in one go. A controller without such an event is asked twice a second.
- **The global lock** (#66). A controller whose `_GLK` asks for it, or whose `_GLK` cannot be read, gets each command under the lock, so the firmware's commands and ours do not mix. A command waits 500 ms for it at most.
- **Not there:** burst mode, SMBus through the controller, and the `GpioInt` controllers of hardware-reduced machines.

**Devices** (#65, `Acpi/Devices`; decided 2026-12-23), once the `_INI` methods have run and, on x64, `_PIC(1)`:
- **What is reported:** each device that is present and enabled and has an id. Its keys are `acpi:<id>` for the `_HID` and each `_CID`, `acpi-uid:<uid>`, and last `acpi-path:<path>`, by which Device knows it again.
- **What is not:** interrupt links, processors, the HPET, the Embedded Controller, and motherboard resources (`PNP0C01`, `PNP0C02`), which only say that addresses are in use. A device whose registers are in use, such as the kernel's own serial port, is logged and dropped.
- **Text from the firmware** loses every character but letters, digits and those of paths. Keys are lines, so a line break in a `_UID` could otherwise make a device a bus.
- **Resources** come from `_CRS`: ports, memory and interrupts. ISA interrupts go through the MADT's overrides. Address ranges count only when the device consumes them. GPIO pins and serial buses are logged, as nothing drives their controllers yet.
- **The PS/2 mouse** is a device of its own in the namespace; its interrupt joins the keyboard's node, since one driver serves the i8042.
- **Host bridges** become `bus:pci-host`, with the MCFG's window for their segment and buses. If the namespace has none, the MCFG's windows are reported alone, so broken AML does not cost the machine its PCI devices.
- **Interrupt routes** (`_PRT`) of the host bridge and the bridges below it. A route names a line or a link device. A link without a line is set to the last one it offers (`_PRS`, `_SRS`).
- **`_OSC`:** hot-plug, PME, AER and the capability structure (ASPM) are asked for, first as a query. The log says what the firmware hands over. Hot-plug decides who deals with the slots (#72); nothing acts on the others yet.
- **Restarts.** A restarted ACPI subsystem reports everything again, and Device keeps what it has. When Device restarts, Init names it to the subsystem again (`UseDevices`).
- **On QEMU:** x64 reports 8 devices and arm64 37, 32 of them virtio-mmio slots, each with 128 routes.

**Events** (#66, `Acpi/Events`; decided 2026-12-24). What follows is for machines with the ACPI interrupt; those without it have event devices (below).
- **The interrupt.** The kernel gives the subsystem the line that the FADT's `SCI_INT` names, after the MADT's override, and no other (`FirmwareRegions.Interrupt`). Without an override it is level-triggered and active low. It is shared, as PCI devices may be on it.
- **Order.** The subsystem notes what is pending and turns those events off, acknowledges the line, and only then runs methods, so a slow one does not hold up the others on the line. An edge (`_Exx`) is cleared before its method and a level (`_Lxx`) after it. Then the event is on again.
- **Which are on:** those with a method in `\_GPE`, and the Embedded Controller's. One that a `_PRW` names is for waking the machine and stays off, unless its device is a button or a lid. One that comes more than 1,000 times in a second is turned off and logged.
- **Fixed buttons.** Where the FADT says that the power or sleep button is a bit of the fixed registers, the subsystem reports a device `bus:fixed-power-button` or `bus:fixed-sleep-button`, with the id that a button device has (`acpi:PNP0C0C`, `acpi:PNP0C0E`). A press is notification 0x80, as from a button device.
- **Notifications** are kept while methods run, at most 256, and dealt with afterwards:
  - 0 and 1 (something came or went): for a PCI device, the host bridge's driver looks at the slot, or at every slot below for 0. For any other, the namespace is read again: Device hears of new devices and loses those that went. A dock is first told that the system takes it (`_DCK`).
  - 3 (eject): Device takes the device from its driver first, with what is below it and what names it in `_EJD`. Then `_DCK(0)`, `_LCK(0)` and `_EJ0(1)` run. If Device does not answer in 60 s, `_EJ0` does not run.
  - Any other goes to the device's driver.
  - `_OST` tells the firmware how 0, 1 and 3 went.
- **The global lock.** `\_GL`, and fields with the lock rule, also take the lock in the FACS. The kernel changes its word atomically and finds it itself. A holder that ends gives it back.
- **Restarts.** Pending events stay in the registers, so a restarted subsystem gets them, except a press of a fixed button. It goes by the devices' names, so it need not know Device's numbers.
- **On QEMU:** q35 has two events, for PCI and CPU hot-plug, and a fixed power button.

**Event devices** (#69, `EventDevice`; decided 2026-12-24). arm64 machines have no ACPI interrupt. Instead the namespace has a Generic Event Device (`ACPI0013`), whose interrupts only the firmware's code names.
- **The driver `acpi-events` holds the interrupts,** which Device gives it with the usual checks. So the ACPI subsystem holds no interrupt that firmware code named, and the kernel has no rule for it.
- **`IAcpiDevice.HandleEvent(interrupt)`** says which of the device's interrupts came, by its index. The subsystem takes the line from the device's `_CRS` and picks the method: `_Exx` (edge) or `_Lxx` (level) for a line up to 255, otherwise `_EVT` with the line. The driver names neither.
- What the method notifies goes the same way as on x64: buttons, hot-plug and the rest.
- **On QEMU's `virt`:** interrupt 41, `_EVT`, a power button. Cards are plugged in natively, unless QEMU is started with `-global acpi-ged.acpi-pci-hotplug-with-bridge-support=on`, which leaves it to the firmware's code.
- **Not there:** events that GPIO pins signal (`_AEI`), which need GPIO drivers.

**What drivers may ask** (#67, `DriverRequests`, `Acpi/Devices/DeviceObjects`, `Fans`; decided 2026-12-24). A device with a `_BST`, `_PSR`, `_LID` or `_TMP`, or an event device, gets a handle for its driver, `IAcpiDevice` (0x000F). Device passes it on and revokes it with the device's other resources.
- **One device.** The handle's badge is a hash of the device's path. It means the same device after the subsystem was restarted, so drivers keep their handles. Two devices with the same hash get no answer at all.
- **A fixed list:** `_STA`, `_PSR`, `_LID`, `_TMP`, `_CRT`, `_HOT`, `_PSV`, `_AC0`–`_AC9`, `_TZP`, a battery's `_BST` and `_BIX` or `_BIF`, and the fans of `_AL0`–`_AL9`. No other object can be named, and none that takes an argument.
- **An endpoint of its own,** which Init makes and keeps. A driver's handle cannot reach the methods that are Init's.
- **One thread runs the firmware's code** (`FirmwareRequests`). A request waits for its turn, behind events. Before the firmware is initialised the answer is `WouldBlock`.
- **A battery's serial number** is not passed on: it identifies the machine, and nothing needs it.
- **Fans** run while any thermal zone wants them at any level. Turning one on runs `_ON` of each power resource in its `_PR0`, then its `_PS0`; turning it off runs `_PS3`, then `_OFF`. A resource that any other device names is left on, unless that device is a fan known to be off.
- **Thermal zones** are not devices in the namespace. They are reported as `bus:thermal-zone`.
- **Limit:** once Init has given the subsystem up after repeated crashes, a request waits for ever, so the last readings stay.

**Sleep states** (#68, `Acpi/Sleep`). The machine is turned off with them (#79); nothing sleeps yet.
- **`IAcpi.SleepType(state)`** gives what the sleep-type bits of the PM1a and PM1b control registers take for S1 to S5, from `\_S1`–`\_S5`. They are read once, after the firmware is initialised, and logged. A package may hold two integers or one with both. A value above 7 does not fit the registers, and the state then counts as not offered.
- **`PrepareForSleep(state)`** runs `\_PTS`, then `\_SI._SST`. **`Woke(state)`** runs `_SST`, `\_WAK` and `_SST` again. Each method is optional.
- **Who may call:** Init, which uses it to turn the machine off ([Turning the machine off](#turning-the-machine-off)), and badge 2 (`IAcpi.PowerBadge`), which can do only this. Nobody holds that before suspend (M15).
- **Without the firmware's code.** `PowerOffSearch` looks through a table's bytes for `Name (_S5, Package ...)` with plain integers. The subsystem uses it when `\_S5` cannot be evaluated. It needs nothing of the interpreter, so Init uses it too when the ACPI subsystem does not run (#79). The other states are not searched for: firmware may declare one under a condition, which a search does not see.
- **On QEMU:** x64 offers S3, S4 and S5. arm64's tables have no sleep states; it is turned off through PSCI.
- **Not there:** `_TTS`, wake events (`_PRW`) and device power states, which come with suspend (M15).

**Containment.** Bytecode is not trusted. Errors are values (`AmlError`), never exceptions, and an evaluation that fails releases its mutexes and removes the names it made. `AmlLimits` holds the bounds: 255 nested calls, 2,048 nested terms, 30 s in one loop, 60 s in one evaluation, 2 s in one `Sleep`, 1 MiB in one string or buffer, 65,536 elements in one package, 4 MiB in one copy. The total memory is bounded only by the process's quota; past that the process ends and Init starts it again.

**Tests.** `AmlTests` covers the opcodes on code the test assembles (`Asl`). `AmlContainmentTests` runs endless loops, deep nesting, cut tables and 20,000 randomly changed ones (seeded). `AmlTableFileTests` is opt-in: `DK_AML_TABLES=<directory>` loads real machines' tables, as `/sys/firmware/acpi/tables` has them. `AmlRegionTests` covers PCI addressing, `_REG` and how accesses are split. `AcpiDeviceTests` checks resources, devices, routes, links and `_OSC` on tables made in the test. `AcpiObjectTests` checks what a driver may ask, battery packages good and bad, and fans that share power resources. `SleepStateTests` covers the sleep states, their methods and the search, on the host; in QEMU it writes the S5 value to the control register from outside, and the machine turns off. `EmbeddedControllerTests` runs the controller's protocol, discovery, regions and events on a simulated controller; QEMU has none, so in the system only a controller that does not answer is tested. The `buses` and `supervision` scenarios check the subsystem in the system, and `hardware` checks the kernel's rules on every architecture.

**Conformance.** `AmlConformanceTests` runs ACPICA's own test suite and compares each result with ACPICA's. It is opt-in, since it needs `iasl` and `acpiexec` (package `acpica-tools`) and the suite's sources, which are not in the repository (`research/index.md` says where they are):

```sh
build/aml-conformance.sh <ACPICA source tree>/tests/aslts <directory>     # about a minute
DK_AML_CONFORMANCE=<directory> dotnet test --project tests/Host -c Release
```

The script compiles every module that makes a table for 32-bit and 64-bit integers, with and without the compiler's optimizations, and records `acpiexec`'s output. The suite counts errors with a `\_ERR` method and goes on after them; `AmlInterpreter.GoesOnAfter` lets the test do that, and the subsystem leaves it null. On 2026-12-22, and again on 2026-12-24 after #69 (suite 20260930, `acpiexec` 20251212), ACPICA passed 7,706 checks and this interpreter the same ones but for 84. Those are 18 different checks, most of them in several modules and modes; the test lists each with its reason (serial-bus devices that only `acpiexec` imitates, stores that ACPICA allows only with the interpreter slack Linux turns on, and the like). It fails on any other difference, and on a listed one that is gone. `report.txt` in the directory has the result, and `<module>.ours` what each module printed.

## Turning the machine off

**What there is** (#79, plan §13). `shutdown` and `restart` at the shell, the power button and a critical temperature end everything in order. The machine is off about a second later, and the system volume is clean.
- **Power decides** (`src/User/Subsystems/Power`, `IPower` 0x0019). `Request(TurnOff | Restart)` needs `ServiceRoles.Admin`, which only the shell has. The first reason counts, and it is logged. Power then signals Init's notification, and that is all it can do: it can end nothing itself.
  - It follows `acpi-button.0` to `.7` and `acpi-thermal.0` to `.7`. `IButton.Watch` and `IThermalZone.Watch` wake it when something changes. Every 5 s it looks for the ones it has no session with, since a driver may come late or be restarted.
  - A press before Power followed the button does not count. Sleep buttons and lids do nothing yet.
  - `Hot` does nothing: it asks for a sleep that saves the memory, which comes with M15.
- **Init stops everything** (`Init/Shutdown.cs`), and restarts nothing from then on:
  1. the shell, Deploy and Power;
  2. the apps, below;
  3. Package; then Config and Log write what they hold, and FileSystem flushes every volume and marks it clean;
  4. Storage, then Device with its drivers, which stop their devices;
  5. Console, Time and Input;
  6. the firmware's part, below, then ACPI;
  7. ApiNative, Config, Log, Process and Name;
  8. the kernel.

  A test boot ends with the same steps, without the last one.
- **What hangs is ended.** A subsystem gets 30 s to stop. After 3 minutes in all Init has the kernel stop the machine whatever is left.
- **Apps** hear of it through `NativeApi.Closing(out closing)`: the notification is signalled, and the app has 5 s to finish and exit. One that did not ask is ended at once, and one that takes longer is ended then. `INativeApi.CloseApps` is Init's, and no app is started or restarted after it. In a host test, `HostApi.StopMachine()` signals it.
- **The firmware's part.** Init asks ACPI for `\_S5`'s values and has it run `\_PTS`, for at most 10 s. When there is no answer, Init searches the tables for the values itself (`PowerOffSearch`).
- **The kernel's part.** `MachineStop` stops the other CPUs, then calls the platform. If that does not work it logs `it is now safe to turn the machine off` and halts.

| | Off | Restart |
|---|---|---|
| x64 | `\_S5`'s values in the PM1a and PM1b control registers, then the same with sleep enable | the FADT's reset register, else the i8042 |
| arm64 | PSCI `SYSTEM_OFF` | PSCI `SYSTEM_RESET` |
| riscv64 | SBI System Reset, shutdown | SBI System Reset, cold reboot |

**Limits**
- A button that a device tree describes has no driver, so riscv64, and arm64 without ACPI, stop from the shell only.
- A hardware-reduced x64 machine has no PM1 registers and cannot be turned off yet.
- Nobody is asked first when the button is pressed.

**Tests.**
- `PowerTests` (integration) boots `disk.img`, the image people start. It stops the machine each way while an app writes, checks QEMU's reason (`guest-shutdown` or `guest-reset`), and has `fsck.fat` find nothing. `closing-app` is polite, deaf, or never asks.
- `PowerTests` (analyzers) covers who may ask and what counts. `AcpiTableTests` covers the registers. `hardware` checks that the call is refused without the right.
- `SupervisionTests` stops a program that hangs.
- The `shell` scenario has no Power, so that its tests can press the button and go on.
- By hand only: the 3 minutes and Init's own search, with a build that hung in the firmware's part (x64).

## Driver signatures in user mode

**`DotKernel.Crypto`** (`src/User/Crypto`, #51; decided 2026-12-21). It is safe C#, kind Library, and part of the SDK for every kind of project (#108). A program that uses none of it has none of it in its image. No private key of a signature is ever used on the target, so P-384 does not run in constant time.
- **`Sha256`, `Sha384`, `Sha512`** (FIPS 180-4) hash data that is all there; `Sha256Hasher` and `Sha512Hasher` take it in parts. Their constants were computed exactly from the primes' roots, not copied.
- **`HmacSha256`, `HmacSha384`, `HmacSha512`** (RFC 2104, #108): `Tag` and `Verifies`. The time taken depends on the lengths of key and data and not on what they hold. What was made of the key is cleared afterwards, but a copy that the garbage collector left when it moved something is not.
- **`ConstantTime.AreEqual`** compares secrets, looking at every byte whatever the first ones are. A tag must never be compared with a loop that stops early.
- **`P384`** (FIPS 186-5, SP 800-186): ECDSA verification of IEEE P1363 signatures over SHA-384. `MontgomeryField` does its arithmetic in 32-bit limbs (CIOS) modulo the field prime and the group order, with inversion by Fermat. Points are Jacobian with a = -3 (dbl-2001-b, add-2007-bl, the special cases handled), and u1·G + u2·Q uses Shamir's trick. `r` and `s` must lie in [1, n), and the key on the curve.
- **`P384PublicKey`** reads the SubjectPublicKeyInfo DER (exactly a P-384 key, its point on the curve) or its PEM. Its fingerprint is the SHA-256 of that DER, as `dk-sign` names it.
- **`DriverSignature.Failure`** checks a package's record as `Signer.VerificationFailure` does: format and algorithm lines, the key's fingerprint, the ELF's and the manifest's SHA-384, then the signature over every line before it. It names the first mismatch.
- **Tests.** `CryptoTests` (tooling) checks it against System.Security.Cryptography:
  - the hashes at every length around the block size, up to 1 MiB, whole and in random parts;
  - HMAC for keys around the block sizes, and every changed bit of a tag;
  - the published vectors (`CryptoVectors`: the messages of NIST's examples, and RFC 4231), which `user-bcl` also runs in the guest;
  - the curve's constants against .NET's explicit parameters;
  - 40 random keys and messages, each with a changed message, a changed signature and another key;
  - `r` or `s` of 0 or n, keys off the curve or on another curve;
  - records made by `dk-sign`'s own `Signer`.

## Cryptography for TLS

`DotKernel.Crypto` has what a TLS 1.3 client needs since #93. All of it is safe C# in the SDK, for every kind of project.

| Class | What it does | Specification |
|---|---|---|
| `ChaCha20Poly1305`, `AesGcm` (128 and 256 bits) | encrypt, and show any change; both are an `Aead` | RFC 8439; FIPS 197, SP 800-38D |
| `Hkdf` | makes keys from a secret | RFC 5869 |
| `X25519` | makes a secret with the other side | RFC 7748 |
| `Ed25519` | signs, and checks signatures | RFC 8032 |
| `P256`, `P384` | check ECDSA signatures of a hash of any length | FIPS 186-5 |
| `RsaPublicKey` | checks PKCS #1 v1.5 and PSS signatures: 2048 to 4096 bits, SHA-256 or longer | RFC 8017 |

**Rules for secrets.**
- No table is read at a place that depends on a secret, and no branch depends on one. Others on the same machine can measure both.
- AES has no S-box table. `Aes` keeps 64 bytes as eight planes of bits and computes the S-box, as x^254 and a map of its bits.
- GHASH has no table either. It makes products without carries from ordinary ones, whose digits are four bits apart.
- X25519 and Ed25519 do the same steps for every key, with swaps by a mask.
- This assumes that the processor multiplies in the same time whatever the numbers are. It is not measured on a real processor.
- Keys and what was made of them are cleared after use. Copies that the garbage collector left when it moved something are not.
- What checks signatures (P-256, P-384, RSA) handles only public values and is not constant in time.

**What is refused.**
- `Aead.TryOpen` checks the tag first. After a change nothing is written.
- `X25519.Agree` gives null for a point that gives everybody the same secret.
- `Ed25519.Verify` takes no S past the order and no second encoding of a point.
- `RsaPublicKey.VerifiesPkcs1` makes the whole expected block and compares it. It never reads the padding.
- RSA keys with an exponent below 65537 are refused.
- A key of the wrong length gives null.

**Nonces.** The caller must never use a nonce twice with one key. `Aead` cannot check that.

**Speed**, from `user-bcl` in QEMU's emulator. It only compares them with each other.

| | x64 | arm64 | riscv64 |
|---|---|---|---|
| ChaCha20-Poly1305 | 5.4 MiB/s | 6.0 MiB/s | 2.5 MiB/s |
| AES-128-GCM | 0.9 MiB/s | 1.0 MiB/s | 0.8 MiB/s |
| AES-256-GCM | 0.6 MiB/s | 0.7 MiB/s | 0.6 MiB/s |
| X25519, one multiplication | 6.8 ms | 6.5 ms | 6.3 ms |

So a client asks for ChaCha20-Poly1305 first. The processors' own AES instructions are not used.

**Tests.** `EncryptionTests` (tooling) uses random input beside .NET's implementations. .NET has no X25519 or Ed25519 that is used here, so `Crypto25519Reference` computes them once more with big integers, from the formulas of the RFCs. The tests also change every bit of a message, its nonce and its tag, and make a forged RSA padding with a private key. `CryptoVectors` holds the published vectors, which `user-bcl` also checks in the guest on every architecture.

## TLS

**What it is** (#93). `DotKernel.Tls` (`src/User/Tls`, safe C#, in the SDK) is the client's side of TLS 1.3 (RFC 8446). `TlsClient` works on bytes and knows no socket. `TlsStream` in `DotKernel.Api` puts it on a TCP socket.

**For an app:** `NetworkAccess.ConnectSecurely(host, port, timeout, out stream, out failure, protocols)`.
- The manifest needs `time` among its services, as certificates run out.
- `failure` says why a server was refused; `Describe()` gives it in words.
- With a `RootList` the app says itself whose word counts, for a server of its own.
- `Receive` gives nothing with `Ok` only when the server said that this was all. A connection that just ends is `PeerDied`.

**What is spoken**

| Part | Taken |
|---|---|
| Version | 1.3 alone |
| Ciphers, best first | ChaCha20-Poly1305, AES-128-GCM, AES-256-GCM |
| Key agreement | X25519 |
| Server's signature | ECDSA with P-256 or P-384, Ed25519, RSA-PSS |
| Also | names (SNI), protocols (ALPN), new keys, a server's cookie, the compatibility mode for old devices on the way |

There is no resumption, no early data, no certificate of the client's and no key agreement against quantum computers. A server that can only do P-256 key agreement cannot be reached.

**A certificate** is always checked (`CertificateChain`, RFC 5280 and 9525); nothing turns that off.
- The name must be among the certificate's alternative names. A name in the subject does not count. A star stands for one whole part.
- Every signature up to a trusted root, the times, the uses, the lengths of paths and the limits on names are checked. A critical extension that is not known refuses it.
- RSA keys below 2048 bits and SHA-1 are refused.
- The certificates may come in any order. Every way to a root is tried, with at most 64 signatures and 250,000 comparisons of names. A server could otherwise keep the client busy without end.
- Without a clock that was set, no certificate is valid.
- **Whether a certificate was revoked is not asked**, and neither certificate transparency.

## Trusted authorities

**Whose certificates apps believe** (#93): Mozilla's list, from a release of NSS.

| | |
|---|---|
| Version | NSS 3.135 (`NSS_3_135_RTM`), pinned in `build/roots.env` |
| File | `lib/ckfw/builtins/certdata.txt` |
| SHA-256 | `6d177e33ab54b338edfee24dc3868585833636716a320a725137ab4a15927292` |
| Trusted for servers | 113 of 168 certificates |
| Licence | MPL 2.0; the file is fetched and not in this repository |

`build/lib/roots.sh` downloads the file into `.cache/roots/<version>/` and checks its SHA-256 on every build. `tools/TrustedRoots` (`dk-roots`) takes those for servers, with the last date that Mozilla gives for some, and writes `out/trusted-roots`. It refuses a list with anything that it does not expect. The image has the result as the initrd's `trusted-roots`.

When the pin was set (2026-12-29) the file was compared with the one in `nss-3.135.tar.gz` from `ftp.mozilla.org`: they are the same. That archive's SHA-256 matches Mozilla's `SHA256SUMS`. **To take a newer list:** do the same comparison, then change the version and the hash in `build/roots.env` and here. An image keeps the list that it was built with.

**In the system.** Init gives the list to the Package subsystem, once. An app asks ApiNative for the authority with a certain name, and gets its key and its dates (`INativeApi.TrustedRoot`).

**The owner's changes** are in `/Apps/trusted authorities` as two copies (`TwoCopies`), and count from the next connection on. Each is in the audit log.
- `trust add <file>` takes one certificate, as text (PEM) or bytes (DER), and says whose it is.
- One that is good only for some names is refused, as those limits would not be kept with it.
- When the changes cannot be read, nobody is trusted: a removed authority must not come back through a damaged disk.

## Device subsystem

**Who holds what** (#51, plan §8, §8.1). Init starts Device through Process with its endpoint, a Process capability (badge 4) and, since #52, the hardware root, then moves it a copy of the initrd (`UsePackages`). That copy is a memory object, which is move-only, so it cannot be an initial grant. Device's quota: 64 MiB, 384 capabilities and, since #70, 48 threads. Each run of pages its heap maps is a memory object, and so a capability, so reading the packages fills the default 64. Device carves every resource a bus driver describes (#52); no driver holds the root. Since #55, Init also gives it the subsystems drivers feed (`UseServices`), and besides the platform's root node `StartPlatform` makes `bus:boot-framebuffer` and `bus:boot-clock` from the kernel's firmware copies 3 and 4 (see Device drivers). Any driver bound to a node Device made gets that node's firmware copy; bus drivers cannot describe one.

**The index** (`Packages`, `DriverIndex`). A `drivers/<name>/` package is indexed only if:
- its signature record verifies with the build key, the `dotkernel-build.pub` that `build.sh` puts in the initrd;
- its manifest parses;
- `DriverAbi` accepts its ABI;
- it names this architecture (`Platform.Architecture`, from the image's ELF header).

Each refusal is logged with its reason. Of the drivers whose match keys a node has, the most specific wins: an exact device, ACPI or device-tree id (10) beats a class, which counts its fields. Then the newest version wins, then the name. The trust is only as strong as the initrd's, until secure boot; it becomes a real barrier once drivers come from `/System/Drivers` (M11).

**`IDeviceManager`** (0x0008). Calls need the role their group names (`ServiceRoles`).
- **Buses** (source): `BeginNode(keys, parent)`, then `AddResource(node, Capability, kind, index)` for each resource, then `CommitNode`; later `RemoveNode(node, surprise)`, which a bus driver also calls for a child it reported (`DeviceContext.RemoveChild`). Kinds: `Mmio`, `PciConfig`, `IoPorts`, `Irq`, `Grant`, and `FirmwareObjects` (#67), the only one the ACPI subsystem may add.
- **Admins:** `List(index)` gives name, version, whether it runs and its devices. `Load`, `Unload` and `Reload` are queued. `Reload` also offers the driver every device it is the best match for and nothing drives, so one it refused gets another try (#153). When a subsystem restarts, the drivers that feed it reload, even one that refused a device and has stopped since, but not one an admin unloaded. `NodeAt(index)` gives a node's id, parent, first match key, driver and published name, and `Kill(driver)` ends the running instance as a crash would, so the usual restart follows (#149).
- **Node numbers** are never those of an earlier Device: Init tells each how many there were, and each counts from a million times that (#161). What is reported before Device has its driver packages is bound once it has them. `HasNode` says whether a node of the caller's is still there.
- **FileSystem** (#75): `ReportChild` with only `fs:`, `fs-type:` and a last `volume:` key, `AddResource` with only a `Volume`, `RemoveNode` for its own nodes, and `RemoveAll(notification)`, which signals when every driver has finished with them. A `Volume` goes only to a driver of the filesystem kind.
- **Drivers:** `Publish(device, endpoint)`, with the badge Device gave their instance (bit 50 and the instance's number).
- **Firmware** (#66), for devices it reported, by their last key: `NotifyDevice(name, value)`, `CheckSlot(bridge, bus, slot)`, and `EjectSlot` and `EjectDevice`, which signal a notification once nobody uses the device any more. All go through the worker, so they keep their order.
- **Clients:** `OpenSession(name)` gives a capability to the published endpoint badged for that session alone, then released from Device's table after the reply. Names are `<driver>.<n>` and survive restarts.

**Binding.** Every call into a driver runs on Device's worker thread, never on its IPC thread: a driver publishes from inside `AddDevice`, so Device must stay free to answer it. For a node, the worker:
1. starts the driver's one instance through Process if none runs. The instance gets only a control endpoint (Receive) and its badged Device capability, and its `Start` runs. Nobody else can receive on that endpoint, so it closes when the driver dies and a call Device is making fails with `PeerDied`. IPC sends copies, so Device closes its own of everything it makes to send, here and for each resource (#141).
2. gives it a child of each of the node's resources its manifest's `capabilities` line allows:
   - registers and configuration space with `mmio`;
   - ports with `ioports`;
   - lines with `irq`;
   - the grant with `dma` or `irq`;
   - the handle to the ACPI subsystem with `firmware` (#67).
3. calls `AddDevice`.

Removing a node calls `RemoveDevice` and revokes every child (`Capability.Revoke`). With #54's rules, that unmaps the driver's registers and closes its ports at once.

**Crashes and unloading.** A watcher per instance waits for Process to signal its end. If Device did not ask for it, the instance's children of every node are revoked, and it restarts after 100 ms, doubling up to 5 s, with its devices given back. After more than 5 crashes in a minute it stays down. `Unload` removes each device, calls `Stop`, closes the control endpoint and kills the process. `Reload` unloads, then starts it again and binds the same nodes. When Device stops it ends every instance, so no driver outlives it.

**Hot-plug** (#57, plan §8.2; decided 2026-12-21). A device reported while the system runs goes the boot path: `ReportChild` (or `BeginNode`), its resources, the commit, then binding. Removal is one path, whatever asks for it.
1. **The children go first,** deepest first. A bus's children are removed in order when the bus itself is taken back.
2. **The driver is told,** under `Guarded`'s 10 s limit: `IDriverControl.RemoveDevice(device, surprise)` (the flag is new) reaches `IDriver.RemoveDevice(device, surprise)`. Before the driver hears of it, the SDK:
   - shuts every endpoint the device published (`EndpointShut`, `DeviceRemoved`), so its clients' calls end with `DeviceRemoved`;
   - marks every `Irq` handed out for it removed and signals it, so a thread waiting on one wakes with `DeviceRemoved`.

   The driver then quiesces the device, or, after a surprise, fails what is outstanding without touching it. Before it returns, nothing of its may still touch the device: edu-driver's service holds a per-device lock while it uses the registers, and `RemoveDevice` takes it. It should close its published endpoints, not revoke them: revoking would take the clients' sessions too, and they would see an invalid handle instead of the reason.
3. **Then Device revokes** every capability it gave the driver for the device. A surprise keeps this order: a vanished PCIe device's registers read all-ones, so a driver told first does not fault.
4. **Then the node goes,** and its name with it.

What else changed:
- **Per-device capability trees.** DMA memory and MSIs made through a device's grant are now children of the grant's capability (`CapabilityTree.GrantUnder`). So revoking the device takes them too, and the grant's requester id is free again at once.
- **Names.** A device's name is `<driver>.<n>` with the lowest `n` no current device has, so a device that goes and comes back has its old name.
- **Idle instances.** An instance left with no devices is stopped 30 s later (`device: stopping <driver>, idle with no devices`). This counts from its last device going, or from its start if it never had one, and covers bus drivers too. Device's worker wakes every second to look.

**SDK** (`DotKernel.Drivers`).
- **`IDriver`:** `Start`, `AddDevice`, `RemoveDevice`, `Stop` and `Suspend`.
- **`DeviceContext`:**
  - `MapRegisters(n)`, `OpenPorts(n)` and `Configuration()` give a `RegisterBlock` or a `PciConfig`;
  - `LineInterrupt(n)` and `MessageInterrupt()` give an `Irq`;
  - `AllocateDma(bytes)` gives a `DmaBuffer`;
  - `Publish(endpoint)` gives Device a copy that can only send and be badged.

  Each resource can be taken once.
- **`DriverHost.Run(driver)`:** serves `IDriverControl` (0x0009) for Device, gathering each device's resources into its context. It ends the process when Device closes the control endpoint.

**Tests.** `DeviceTests` (integration) boots `devices` on every architecture with edu. Since #57, device-tests also reports edu again while the system runs, removes it by surprise and in order with a session open (the session's calls end with `DeviceRemoved`; where MSIs exist, edu-driver's interrupt wait wakes with `DeviceRemoved`), and waits for the idle stop. Each resource it gives Device it then closes, since IPC gives Device a derived copy and its own would keep the carving. `EndpointShutTests` (kernel-tests, in `user-syscalls`) checks the reasons and refusals; `CapabilityTreeTests` checks that a grant's revocation takes what was made under it; `DriverIndexTests` checks naming.
- Device indexes `edu-driver` and `test-driver`, and refuses three fixtures that `build.sh` makes from the test driver: a manifest changed after signing, and re-signed manifests with ABI 9.0 or another architecture.
- `device-tests` (Init gives it Device as source and admin, Device without a role, and the hardware root) reports edu and a node no driver matches.
- `edu-driver`, now an `IDriver` (#53's direct modes kept), drives edu and publishes `IEduDevice`. Two sessions get different badges.
- Then:
  - a call that crashes the driver brings it back, with edu, through a new session;
  - `Reload` does the same;
  - removing the node takes edu away from the driver and its clients;
  - `Unload` ends it;
  - a caller without the role is refused.

`DriverIndexTests` (host) covers match order, versions, names and the crash window. `InitLoaderTests` covers walking an archive's members (`TarArchive.TryNext`, `ProgramArchive.Names` and `Read`).

**One instance for each device** (#76). With `instances = per-device` in its manifest a driver gets a process for each device, or one that has none left. Each has a restart count of its own, so one device's crashes do not stop the others from coming back. `Load` and `Reload` start one instance, and more as devices are bound; `Unload` ends all of them; `Kill` ends one. A filesystem driver of this kind has 16 MiB, 8 threads and 128 capabilities.

**Sharing** (#150). `SharingTests` (integration, the `sharing` scenario, every architecture) attaches two virtio consoles and holds the far end of each:
- one `virtio-console` instance has both devices, and each device reaches only its own far end;
- two client processes, each with its own session, write to `virtio-console.0` at once. Every line arrives whole and in order, and after one closes its session the other still writes and reads.

A device counts as its driver's (`List`, `NodeAt`) from when it is bound. Its name appears later, when the driver publishes it, so a client waits for the name.

## Storage subsystem

**Role** (#71, plan §8.2, §11; `src/User/Subsystems/Storage`). `storage` finds the volumes on every disk and serves each through a write-back cache. Init starts it after Device, supervises it, and stops it before Device. It holds its endpoint (Receive), Device with the `Storage` role, and its Config section, and nothing else. Quota: 64 MiB and the size of the initrd, 24 threads, 256 capabilities and CPU weight 16, a driver's: a call runs in its caller's time, and the default of 64 left Process too little to start a program beside the drivers. At most 16 disks.

**`IStorage`** (0x0015).
- `NextVolume(after)`: the next volume, with its name (`<disk>.p<n>`, 0 for a whole disk), type, id, label, place and size. For the `Storage` and `Admin` roles.
- `OpenVolume(name)`: a session that speaks `IBlockDevice`. For the `Storage` role alone. The session's badge says which volume it has; each place is counted from the volume's start and checked against its end. Storage first asks Device whether the disk is still published, and gives `DeviceRemoved` when it is not: after a restart of Device, Storage may not have noticed yet, and its cache would go on answering for a disk without a driver (#164). It then asks the new Device to tell it of changes, and looks again.
- `WatchVolumes(notification)`: signalled when volumes come or go. There is one watcher for each badge, and a second call takes the first one's place.
- `UseInitrd(archive)`: for Init alone. The archive becomes the disk `initrd` with one read-only volume, `initrd.p0` (#76). Init gives it again when Storage has restarted.

**Following the disks.** Device's `NextPublished(after)` and `WatchPublished(notification)` give each caller what is for its role: disks for `Storage`, and volumes for `FileSystem` (#75). Both walks go by a number that only grows, also across a restart, and not by an index: when something disappears during a walk by index, the next one is skipped, and Storage would take a disk that is still there for gone. Storage also asks again every 5 s, for a Device that was restarted. Each disk has a thread that reads its table and then serves it, so a slow disk holds up no other.

**Partition tables** (`Partitions/`, pure).
- GPT: signature, revision, both checksums, the header's own place, and entries within the usable blocks. If the first copy fails, the one in the last block is used and the log says so. At most 1,024 entries and 256 KiB.
- MBR: four entries and a chain of logical ones, which only goes forward and stays in the extended partition.
- No table: a FAT, exFAT or NTFS boot sector makes the whole disk volume 0.
- Anything that contradicts itself or the disk, or two volumes that overlap, refuses the table whole. Nothing is ever written to one. Control characters in labels become `?`.

**The cache** (`Cache/BlockCache`, pure): 2 MiB for each disk in units of 4 KiB, each with a valid and a dirty bit per block, so a write neither reads nor rewrites its neighbours.
- **Order:** `Barrier` ends an epoch. An epoch is written and flushed before the next is begun. A unit changed in an earlier epoch is on the medium before it changes again.
- **Failure:** a change is forgotten only when the disk has confirmed a flush after writing it. Until a later try succeeds, `Write` and `Barrier` give `DeviceError`, and `Flush` tries again.
- **When:** on `Flush`; when half of the units are changed; `write-back-seconds` (Config, 5) after the oldest change; and when Storage stops. When a driver or its disk goes, what was not written is lost, and the log says how much at most.

**Tests.** `BlockCacheTests` (host) runs random requests on a disk with a volatile cache, and after every write and flush checks what a power cut could leave against every barrier and flush. Five deliberate faults in the cache are each caught by it. `PartitionTableTests` reads disks made by `sgdisk`, `sfdisk` and `mformat`, damaged ones, and 9,000 random damages. `VolumeTests` (the `volumes` scenario, every architecture) runs on six disks that `sfdisk` made, kills each driver, Storage itself and Device, and compares every byte of the files: after 10 s without a flush, and at the end. UEFI firmware repairs a damaged GPT at boot, so that disk is read-only.

## FileSystem subsystem

**Role** (#75, plan §8.1, §11; `src/User/Subsystems/FileSystem`). `filesystem` mounts every volume that a filesystem driver knows, the system's at `/` and any other at `/Volumes/<volume name>`, and serves the files. Init starts it after Storage, supervises it, and stops it before Storage. It holds its endpoint, Storage and Device with the one role for it on each, and Time. Quota: 32 MiB, 80 threads, 256 capabilities, CPU weight 16. At most 16 volumes. The drivers that ship are in [Filesystem drivers](#filesystem-drivers).

**`IFileSystem`** (0x0017), and `OpenedDirectory` and `OpenedFile`, which clients use.
- **A capability is the only way in.** A session is one open file or directory, with the right to read, to write or both. Every path starts there. `..` is refused, not resolved, so no path leads out. A session opened through another has at most its rights, and ends with it. Only an admin's capability is `/` itself, and ApiNative's is `/Data` (`ServiceRoles.AppData`, #74); one without a role gets `MissingRights`. Nobody can remove or rename the directory that their own capability is.
- **Requests:** `Open`, `MakeDirectory`, `Remove`, `Rename` (within a volume; it never replaces), `Stat`, `ReadDirectory`, `Read`, `Write` (also at the end, in one step), `SetLength`, `Flush`, `Close`, and for admins `NextVolume`.
- **Badges** are never used twice, also not after a restart, so an old capability never reaches another's file. At most 1,024 sessions, 256 for one admin and 48 for one app.
- **Data** travels in memory objects that move to the driver and back, at most 1 MiB each.

**`IFileSystemDriver`** (0x0016) is what a driver publishes for each volume. It knows nodes, not paths: `Lookup` and `Create` give a node held until `Release`. FileSystem follows paths one name at a time, checks rights, and gives the time. Names are at most 255 characters and paths 256.

**Finding a driver** (the owner's choice, 2026-12-25). FileSystem reads a new volume's first 512 bytes through Storage, and reports it to Device with the keys `fs:<format>` and `fs-type:<partition type>` and a session to the volume. Device starts, supervises and restarts the driver as any other. Storage's session is a capability that Device can take back, so a driver loses the volume when its node goes.

**The system volume** (#77; the owner's choice, 2026-12-26) is the partition that Limine loaded the kernel from.
- **Which one:** Limine's record of the kernel file has the partition's unique GUID (`gpt_part_uuid`). The kernel keeps it (`Core/Boot/BootVolume.cs`) and gives it to Init in `StartInfo`, and Init gives it to FileSystem as its argument. It is unknown when the kernel did not come from a GPT disk; then nothing is mounted at `/`, and the log says so.
- **Two with the same GUID:** the one found first is the system's while it stays, and the other is in `/Volumes`. FileSystem cannot tell a copy of the system disk from the original.
- **Its directories** `/System` with `Logs` and `Config`, `/Apps`, `/Data` and `/Home` are made when missing and flushed, before the volume is mounted (`SystemLayout`). What is there stays. When one cannot be made, the log says so and the volume is mounted without it.
- **`/Volumes`** exists in FileSystem alone, and hides a directory of that name on the system volume.

**An app's own directory** (#74, plan §3 P1) is `/Data/<app>`, and the only files an app can reach. No line in its manifest is needed.
- **Getting it:** `NativeApi.Data` asks ApiNative, which makes the directory when it is missing and gives the app a session to it, to read and write. ApiNative itself reaches `/Data` and nothing else, and neither it nor an app can list the volumes. `NotFound` means that there is no system volume.
- **Names:** FAT ignores case and has short names such as `GREETE~1`. An app gets a directory only if its name has nothing but small letters, digits, `-`, `_` and `.`, with no `.` at either end (`AppDirectory`), so its name can mean no other app's directory.
- **Limits:** what an app opens counts for that app alone, at most 48 sessions with the one that ApiNative keeps. How much of the disk it may fill is not limited.
- **The end:** ApiNative keeps a session for each app that asked, and every session the app gets is opened through that one. When the app ends, also by a crash, ApiNative closes it, and with it everything the app had open. The files stay.
- **After a restart** of the driver, Storage, Device or FileSystem, the app asks again and gets the same directory. A new ApiNative closes what the old one had open for its apps.
- **In a unit test,** `HostApi` has no files: `Data` gives `NotFound`.

**When something goes.**
- **A slow driver:** at most 3 calls are in one driver at a time. The next gets `WouldBlock`, and the client library tries again. FileSystem has 3 threads for each volume and 4 more, so a hung volume holds up no other.
- **A driver that dies:** what was open on its volume ends with `PeerDied`; the volume is mounted again when Device has restarted the driver.
- **A disk that goes:** what was open ends with `DeviceRemoved`. Storage logs how much it had not written yet, and the driver logs when it still had changes itself. FAT's clean bit stays cleared, so the next mount counts the free clusters again.
- **A disk that is to be taken out** (#72). Storage lists it in `NextLeaving` and waits 25 s for `ReleaseVolumes`, the answer for all of its volumes.
  - FileSystem holds each volume: new calls wait as for a busy one, those under way end, and everything is flushed. If one cannot be flushed, all go on as before, with their files open, and the disk stays.
  - Otherwise the volumes are unmounted, what was open ends with `DeviceRemoved`, and their drivers finish with them, which sets FAT's clean bit. Only then is the answer yes.
  - When the disk stays after all, because Storage could not write its cache or another disk in the slot stays, its volumes are mounted again.
  - The disk with the system volume always stays.
  - After a failed write Storage takes no more until a flush goes well, so a client whose disk stayed flushes first.
- **FileSystem, Storage or Device restarts:** every volume is taken from its driver and mounted afresh. A new Device knows nothing of what was reported to the old one: FileSystem asks it (`HasNode`) about each volume that has no driver ready, and reports it again (#161). Clients open their files again. What was flushed is there.
- **The end:** FileSystem flushes every volume, then has Device take them from their drivers (`RemoveAll`), and waits for that. It logs a line before each of the two (#165).

**Tests.** `AppDataTests` and `AppDirectoryTests` (host) cover apps' directories: ways out, limits, what ends with an app, and names. In the `system` scenario `data-app` adds a byte to its file in each of ten runs over two boots, tries twelve paths out of its directory beside a file that is there, and runs again after each kill, ApiNative's too.

`SystemLayoutTests` (host) covers the system volume's directories, and `LogDiskTests` and `ConfigDiskTests` (host, #78) what Log and Config write: a loss of power at every change, damage at every byte, and any bytes at all in the files. `SystemVolumeTests` (the `system` scenario, every architecture) boots a copy of the disk image twice, with `run.sh --image`, beside a disk that has an EFI partition too: `/` is the right one, also after FileSystem, Storage and Device were killed, what the first boot wrote is there in the second, also a setting and both boots' log with a whole audit chain, and `fsck.fat` finds nothing wrong.

`HeldVolumeTests` and `LeavingDisksTests` (host, #72) cover a volume that is held, and late, missing and refusing answers. `FileHotPlugTests` (the `file-hot-plug` scenario, every architecture) plugs in a FAT32 disk behind a PCIe root port and ejects it with files unflushed and one open; `fsck.fat` finds it clean, with every byte. A disk that fails one write stays, and leaves the next time. One that is pulled out while files are written comes back with everything that was there before. Not automatic: that the system's own disk is refused, which was tried by hand on x64.

`MountTableTests` and `FileRequestsTests` (host, `tests/Analyzers/FileSystem`) run paths, rights, sessions, mounts and failures against `MemoryTree`, a filesystem in memory. `FileSystemTests` (the `files` scenario, every architecture) uses the same tree in a driver, `test-fs`, with one volume on virtio-blk and one on NVMe. `file-tests` runs every request, the refusals, 1,500 rounds with a steady capability count, and a slow volume beside a quick one. It has the filesystem driver, a disk's driver, FileSystem, Storage and Device killed, and the NVMe drive pulled out with a file open and plugged in again. An image built for one architecture boots only there: build `all` before running the test for each.

## Network subsystem

**Role** (#88, plan §12; `src/User/Subsystems/Network`). `network` is the TCP/IP stack, on every card that Device publishes. Init starts it after Package, supervises it, and stops it before the filesystems, while its cards still work. It holds its endpoint (Receive), Device with the `Network` role, and its Config section `system.network`. The shell shows it with `net` and `ping`.

**`INetwork`** (0x001C). With the role `Subscriber` a caller sees the interfaces, addresses, routes and the servers that the networks name (`ServerAt`), and is told when they change. Only with `Network` can it ping, look up names and open sockets. No call waits; a notification says when there is something to fetch.
- **`IUdpSocket`** (0x001D) is a session of its own, on an endpoint that the subsystem makes itself. So the sockets of an earlier Network reach nobody. Up to 1000 bytes go in the call, more in a memory object. A socket goes when its owner's notification does, which is looked at every five seconds. What is sent to everybody reaches no socket.
- **`ITcpSocket`** (0x001E) is a connection, from `OpenTcp` or from an **`ITcpListener`**'s `Accept` (0x001F, `ListenTcp`). `Send` says how much it had room for, and a signal says when there is room again or something to read. `Receive` gives nothing with `Ok` once the other side has finished. When a connection breaks, every call gives the reason. After `Close`, or when the program ends, what was sent still goes out.
- **`BeginLookup` and `EndLookup`** (#89) find the addresses of a name, as `BeginPing` and `EndPing` do an echo. `NameLookup` waits for it.
- **Limits:** 64 sockets of UDP, 128 of TCP and 32 listeners for all programs together (`Sessions`), since each takes a capability.
- **Threads:** one gives the stack what arrives, and the time (`StackRunner`). One follows Device's cards (`CardFollower`). Eight serve calls, one of them those of apps' sessions. One lock is around the stack.
- **`CardLink`** gathers what the stack sends, and hands the driver one batch when the stack has done its work. While the driver has eight, frames wait in the next. A batch that the driver refuses is lost, as on a cable. Memory of batches that were sent is used again.

**`NetworkStack`** (`Stack/`) has no threads, makes no system calls and knows no clock. Frames and the time go in, frames come out at each interface's `ILink`, and `NextDeadline` says when it has to be called next. So a test can have hours pass at once. One caller at a time.

- **`Packet`** is made from its data outwards, each protocol putting its header in front. There are at most 512 (`PacketPool`). Without a free one, what was to be sent is dropped.
- **`IpAddress`** holds both kinds, IPv4 as IPv6 maps it.
- **Neighbours** (`NeighbourCache`, for ARP and for neighbour discovery, one each) have the states of RFC 4861, at most 256 on each interface. An answer that nobody asked for is ignored. When somebody claims the address of a neighbour that is known, that one is asked first, and is replaced only if it stays silent for three seconds. A full table gives up the entry that was not used for the longest time.
- **IPv4** (`Ipv4`): a packet is taken only on the interface that has its address, and not when its frame was for everybody. Dropped are sources that cannot be, this machine's own addresses from a card, source routes, and options that cannot be read.
- **Fragments** (`Reassembly`, `PartialPacket`): 8 packets at a time, 4 of one sender, 64 fragments each, for 60 seconds. A packet with two that overlap is dropped whole.
- **ICMP** (`Icmp4`): echoes to this machine alone are answered. Redirects, and questions about time and masks, are not. At most 50 to 99 errors are sent in a second, a number that changes each second. An error that arrives goes on to its protocol only if it quotes a packet from this machine's address.
- **Pings** (`PingTable`): 32 at a time, each known by 64 random bits.
- **UDP** (`Udp`): 128 ports at most. One that is not chosen is random (RFC 6056). An inbox has room for 256 KiB; the rest is dropped.
- **TCP** (`Tcp`, `TcpConnection`, `TcpSender`, `TcpReceiver`; RFC 9293) has window scaling, timestamps (RFC 7323) and selective acknowledgments (RFC 2018), 256 KiB for each direction, and 12 MiB for all connections (`ChunkPool`).
  - *Losses* are found by time (RACK, RFC 8985): what was sent well before something that has arrived is lost, also when it was sent again. A probe asks after the last segment, so that one lost at the end costs no timeout. The timeout is of RFC 6298, a second at the least.
  - *How much is on its way* follows CUBIC (RFC 9438), from 10 segments on. Small pieces are gathered while others are on their way (Nagle), unless the program asks for each at once (`SetPrompt`).
  - *The way's size:* IPv4 packets are not cut on the way. When three timeouts in a row hit long segments, shorter ones are tried.
  - *Strangers* cannot guess a connection: its number and timestamps begin at an HMAC (RFC 6528), its port is random. A reset or SYN must fit exactly, else it is asked about, at most ten times in a second (RFC 5961). There are 256 connections, 64 of them that strangers began and did not finish opening, and 32 that wait on each listener. A half-open one goes after a minute, a silent one that has something to send after 100 seconds.
  - *Offloads:* a segment leaves TCP with the sum of its pseudo-header alone (`Packet.LeaveChecksum`). The card finishes it if it can, otherwise the stack does just before the frame goes. Segments that follow each other go as one of up to 60 KiB to a card that cuts them (`TcpWriter.Gather`); what the connection knows of each stays the same. What arrives is not checked again when the card found it right. Checksums of UDP and ICMP are always the stack's.
  - *Keep-alive* (RFC 9293 §3.8.4, #90) is off unless a program sets it (`SetKeepAlive`). When nothing has come for that long and nothing is on its way, the other side is asked, up to eight times, 75 seconds apart at the most. Then the connection ends with `TimedOut`.
  - *Not there:* duplicate SACKs, and urgent data, which is taken as any other.
- **DHCP** (`DhcpClient`): an address is used once nobody answered two ARP probes for it in a second, else it is declined. The client renews at half the lease, asks every server at seven eighths, and gives the address up at the end. When the system stops it gives it back. It says nothing of the machine but its card's address. Offers without a usable address, mask or server, or for less than a minute, are ignored, and so is a gateway that is not on the cable. Several cards in the same network are not supported: the first route is taken.
- **Servers** (`NamedServers`, #89): for names from DHCP and from routers (RFC 8106), for the time from DHCP. At most three of each for an interface and way. They go with the lease, the lifetime or the link. An address that is not another machine's is not taken.
- **Names** (`Resolver`, `Question`, `DnsMessage`, `DnsName`; RFC 1035): a stub that asks the servers of the networks in turn, up to three rounds and 20 seconds. No server is built in.
  - *Forged answers:* each question has a random number and a random port, and only the server that was asked can answer, to the same question (RFC 5452). Callers that want the same share the question. Nothing in an answer counts that does not follow from the question by its aliases, eight at the most. Whoever can read the questions can still forge an answer; DNSSEC and encrypted DNS are not there.
  - *What is left out of an answer:* addresses of this machine itself, so that nobody reaches its own services through a program here, and those of groups.
  - *An answer that does not fit* is asked for over TCP (RFC 7766), up to 8 KiB.
  - *What is kept:* 256 answers for as long as they say, a day at most, and that there is none for an hour at most (RFC 2308). All go when the servers change, as another network can know other names.
  - *What is never sent:* `localhost`, which is this machine, and `.local`, `.invalid` and `.onion`. Names have letters, digits, hyphens and underscores. They are not logged.
  - *The order of the addresses:* those that there is no way to come last, IPv6 before IPv4 when both ends are of the same reach.
- **IPv6** (`Ipv6`): as for IPv4, a packet is taken only on the interface that has its address. At most 8 headers in front of the data are read. Dropped are routing headers with a way still to go, options for the way that are not at the front, fragments of fragments, and IPv4 addresses written as IPv6. Longer packets than a way allows are sent in fragments. What a router says of that is believed only about a packet that this machine can have sent, for ten minutes, for 64 machines, and never for less than 1280 bytes (`PathMtus`).
- **Neighbour discovery** (`NeighbourDiscovery`, RFC 4861) takes only messages that passed no router, and that name the card which sent the frame. Redirects are not followed. `GroupReports` tells switches and routers which groups the machine listens to (MLDv2).
- **IPv6 addresses** (`Ipv6Configuration`, RFC 4862): one for the cable, and two in each network of 64 bits that a router tells of. Each is used once nobody answered for it in a second; when somebody does, another is tried, three in all.
  - *The lasting one* (RFC 7217) is the same whenever the machine is in that network, another in every other network, and tells nothing of the card. It is made from a secret of 256 bits, `address-secret` in the Config section, which is made at the first start, stays on the system volume and is not logged. Without a system volume the address is another after each start.
  - *The temporary one* (RFC 8981) is random and is used for a day, 14 to 24 hours; its successor is ready before that. What the machine sends goes out from it, so nobody outside can follow the machine by its address (`SourceChoice`, RFC 6724).
  - *What a stranger can do:* anybody on the cable can play the router. So there are at most 8 networks that a router tells of and 16 routes on an interface, a lifetime cannot be cut to less than two hours, and the hop limit and times that a router names are not taken.
- **Limits of IPv6 so far:** an address for the cable (`fe80::`) has no interface with it, so with several cards the first route is taken. Of several routers the first is used until it is gone. There is no DHCPv6.
- **Loopback:** what the machine sends to any address of its own never gets to a card.

**The network for apps** (#90, #91). An app reaches it as far as its manifest says and the owner has not taken away. The Network subsystem enforces that; nothing comes in to an app that may not listen.
- **With whom** (`network`), in both directions: `machine` is this machine itself, `local` the local network, `internet` everything else. `Reach` tells them apart. Local are private, link-local and unique local addresses, those on a cable of this machine, its routers, and groups that stay in a network. An IPv4 address inside one of IPv6 (NAT64, 6to4) counts as what is inside. In doubt an address is local, so that an app for the internet does not reach a device at home.
- **When it is looked at:** as a connection is opened or comes in, and for each message of UDP. Otherwise the call gives `MissingRights`. A stranger who may not come in gets the same answer as from a closed port.
- **Names** need `internet`, besides `localhost`, as a question leaves the network. So an app with `local` alone has to be told addresses.
- **Listening** (`listen`): `NetworkAccess.ListenTcp` and `ListenUdp`, at a port of the manifest's. If others than this machine can come in, the trusted prompt asks the owner the first time. The answer counts for exactly these networks and ports, so a new version of the app that wants others is asked about again. When nobody answers in two minutes, the app is refused until it is started again.
- **The owner:** `net apps` in the shell shows what the apps that run or are installed may do. `net block <app>` takes the network from one at once, with all that it has open, and `net unblock <app>` gives it back and forgets the answer about listening.
- **Where the decisions are:** in Config, `net.<app>`, which ApiNative (`AppNetworks`) mints and no app can reach; its own section is `app.<app>`. When they cannot be read, or say something unknown, the app gets no network. An app that starts before the system volume is there has what its manifest says until Config has read it.
- **`NativeApi.Network`** asks ApiNative, which has Network make a session for the app (`INetwork.OpenForApp`, the role `AppNetwork`, which allows nothing else). Without the permission it gives `NotFound`, and `MissingRights` when the app is blocked. After Network was restarted every call gives `PeerDied`, and the app asks again.
- **`IAppNetwork`** (0x0020) has only what an app may do: connect, listen, use UDP, look up a name. It shows no interfaces, addresses or routes, and has no pings. Its endpoint is one of Network's own, and the caller's badge is the app (`AppSessions`), so no app can fetch what another asked for.
- **Limits for each app:** 16 connections, 8 sockets of UDP, 8 listeners, 4 lookups. A session goes with the app's process, within five seconds.
- **UDP** without a port of the manifest's has a random one and takes messages only from an address and port that the app has written to, the last 32 (`UdpPeers`). A protocol whose server answers from another port needs a port in `listen`.
- **`DotKernel.Api`:** `NetworkAccess` (`Find`, `Connect`, `OpenUdp`, `ListenTcp`, `ListenUdp`), `TcpServer`, `TcpSocket`, `UdpSocket` and `NetworkAddress`. Calls take a time limit; those named `Try…` and `BeginConnect` return at once. Sockets can share a `SocketSignal`: one thread waits for it, then tries each of them. A waiting call that took the signal raises it again for the others. `Connect` tries the addresses of a name in turn, each with its share of the time.
- **What goes over a socket can be read and changed on the way** until TLS is there (#93).
- **In a unit test,** `HostApi.GrantNetwork` gives the app an `IAppNetwork` that the test plays.

Tests: `AppNetworkTests` has the sockets of `DotKernel.Api` against such a network, and `ServiceTests` the sessions. `ReachTests` has which addresses are local. `AppNetworksTests` and `AppManifestTests` have the owner's decisions. `NetworkStackTests` runs `network-app` on every architecture against a server and a client on the host, with a yes at the prompt, also after Network was killed, and blocks it at the end. `policy-app` checks that it gets no network.

Tests of the stack: `NeighbourTests`, `Ipv4Tests`, `Ipv6Tests`, `UdpTests`, `DhcpTests` and `TcpTests` (`tests/Analyzers/Network`) against packets that the test writes from the RFCs itself, with 200,000 damaged frames for each kind of IP and 20,000 exchanges with damaged DHCP answers. `TcpWireTests` has two stacks talk, also with cards that fill in checksums and cut segments (`OffloadingCard`), over a simulated cable that loses, repeats, reorders, delays and damages frames and forges others, with and without the options of TCP, and checks every byte and how well a narrow and a long way are used. `ServiceTests` goes through the real messages, with a card whose driver is the test. `SystemVolumeTests` finds the secret of the lasting addresses unchanged after a second boot, and nowhere in the output. `NetworkStackTests` on every architecture has QEMU's three cards, each on a network of its own: its addresses, a ping and a file of 100 kB by TFTP, and 1 MiB there and back over TCP with a server in the test, over each, with IPv4 and IPv6, again after each driver was killed, after the USB adapter was pulled out and put back, and after Network was killed, when the lasting address is the same and the temporary one is not. A client in the test also connects to the guest. `NetworkSpeedTests` measures. `DnsTests` has the names, with 300,000 damaged answers, and `NamesAndTimeTests` has them in the guest on every architecture, with the time, on a network that the test plays itself (`PlayedNetwork`), and sees that nobody else is asked. `NetworkCommandTests` has the shell's commands. It runs without an IOMMU; `NetCardTests` has the cards with one.

**Throughput** over `virtio-net`, measured on 2026-12-29 with `NetworkSpeedTests`: 32 MiB each way between a program in the guest and a server on the host, the middle of three rounds, in MiB/s. QEMU 10.2.1 emulates the four processors (no KVM) on a Ryzen 9 5950X. Its user network has no window scaling, so 64 KiB at most are on their way, and it takes no offloads from the card.

| | x64 | arm64 | riscv64 |
|---|---|---|---|
| Sent | 12.4 | 11.8 | 8.2 |
| Received | 15.9 | 14.6 | 8.3 |
| Sent, before copies went in words (and the offloads) | 10.3 | 10.0 | 7.5 |
| Received, the same | 13.3 | 12.8 | 7.8 |

These figures compare the system with itself; they say little of a real machine. Segmentation by the card was tried only against simulated cards, as QEMU offers it only with a tap device.

## Packages

**What there is** (#78, plan §14.4). The Package subsystem (`src/User/Subsystems/Package`, `IPackages` 0x0018) installs, updates, rolls back and removes apps on the system volume, from `.dkpkg` files. Init starts it after FileSystem, supervises it, and gives it the build key (`UseKey`), the only one whose packages it takes. It also stores drivers ([Drivers on the disk](#drivers-on-the-disk)).

**The format** (`Packager` in `tools/Sign` writes it, `PackageHeader` reads it):
1. `DKPKG1`, a new line and a zero byte; then the length of the text that follows, in four bytes with the lowest first, at most 64 KiB.
2. The text: `dotkernel-package 1`, `algorithm ecdsa-p384-sha384`, `key <fingerprint>`, `kind App` or `kind Driver`, `name <name>`, `version <a.b.c>`, a line `file <architecture or any> <length> <SHA-384> <path>` for each file, and `signature <Base64>`.
3. The files, in the order of their lines, and nothing after them.

- **The signature** is over every byte of the text before its own line, so through the hashes over all of the package. Apart from the format, the algorithm and the key, nothing in the text is looked at before it holds. Its first line differs from a program's record, so that neither can stand for the other.
- **Names and paths** have small letters, digits, `-`, `_` and `.` alone (`FileNames`): on FAT nothing else is sure to mean one file. So no path leads out of its directory.
- **An architecture's program** is `program.tar`: a ustar archive with the ELF, its manifest and its signature record, as in the initrd. `any` is for resources.

**On disk:** `/Apps/<name>/` has a numbered directory for each version, with the package's text (`package`) and the files for this architecture (`files/`), and `choice.a` and `choice.b` (`TwoCopies`), which say which number is current and which was before it.
- A version is written and flushed before the choice names it, and removed only after the choice no longer does. So a loss of power leaves the old or the new version, whole.
- The number that the choice names is never free: when a version turns out to be damaged, the choice is corrected on disk before anything is cleared away.
- When an app is removed, its versions go first and are flushed. With one of the choice's two files gone, the other could name them again.
- What an interrupted change left is cleared away when Package first looks, after its start or after a failure.

**Updates** need a higher version. The version before stays for a rollback, and rolling back twice goes forward again.

**How an installed app starts.** `StartApp` takes an app of the initrd's first. Otherwise ApiNative asks Package for the program, reads the manifest from it, applies the policy, and passes the archive to Process (`PrepareInstalled`). Process makes a copy of its own, which nobody else can write to, verifies the record over ELF and manifest in it, and loads from it. What was changed on the disk therefore does not start. After a crash an app starts again in the version that is then current.

**The data** in `/Data/<name>` belongs to the name, so every version finds it, and also a later installation when it was kept.

**Deploying to a running machine** (`dk deploy`, #78, plan §16):

```sh
dotnet dk run --arch x64 --deploy-port 4445
dotnet dk deploy my-app.dkpkg            # from another terminal
```

- **The line** is the first virtio console, on a loopback port of the host. The Deploy subsystem (`src/User/Subsystems/Deploy`) reads it, in a system that stays up. It takes input from anybody, so it holds only Device without a role and Package's deploying half (`DeployBadge`).
- **The owner decides.** The first request makes Package ask at the [trusted prompt](#trusted-prompt), as Process does for the debugger (`OwnerConsent`). The answer stands until the machine restarts, and anything but a yes is a no. The answer and each deployment go to the audit stream.
- **The package** must be signed with the build key, as any other. Any version is taken, also the same one or an older one.
- **The protocol:** `DKDEPLOY 1 <length>` and a new line. The machine answers in lines: `wait …` while the owner is asked, `send`, then after so many bytes `done <name> <version>` or `no <why>`. `late` means that nothing came for five seconds and the line is free again. At most 32 MiB.
- **On its way** it is `/Apps/incoming package`, a name no app can have, and goes when it is installed or refused, with the next one, or when Package looks at the store next.
- There is no `dk package` yet: `dk-sign package <package> <name> <version> <architecture>=<image>… [resources=<directory>]` makes one from what `build.sh` built, of apps or of drivers, as they were signed.
- **A driver** (#80) is stored in any version, and loaded again at once when it runs.

**What it does not do:** somebody with the disk in their hands can put an older signed version back, since nothing in the system remembers versions elsewhere.

**Tests.** `PackageHeaderTests` (host): a change of any byte, any length, another key, wrong text that is signed. `PackageStoreTests` (host, through FileSystem over memory): the whole cycle, a package changed in any byte, and each change with a loss of power at every write. `PackageTests` (every architecture) types it all at the shell, with the packages on a second disk, and changes an installed program from outside between two boots. `build.sh` makes its packages in `out/app-packages` from `package-app`, which is in no initrd. `DeployTests` (host) runs both ends of the line against each other, with a slow owner, a sender that stops, and noise; `DeployTests` (every architecture) deploys into a running machine after a yes, and is refused after a no.

## Repositories

**What it is** (#92, plan §14.4). A repository is a directory on any HTTPS server, with `.dkpkg` packages and a signed `index`. A new system knows none and contacts nobody (the owner's choices, 2026-12-29). The owner adds each one, and the system looks only when somebody types a command.

**The index** is a text signed like a package's header (`SignedText`), at most 256 KiB:

```
dotkernel-repository 1
algorithm ecdsa-p384-sha384
key <fingerprint>
name <name>
number <n>
expires <seconds since 1970>
package <App or Driver> <name> <version> <length> <SHA-384 of the package's text> <file>
signature <Base64>
```

**Making one:** put the packages in a directory, then run `dk-sign index <directory> <name> <number> [days]`. Each new index needs a higher number. It is good for 30 days unless told otherwise, so it has to be signed again before that, also when nothing changed.

**Who does what**
- The shell (`RepositoryCommands`) has the app `fetch` get each file, with the most bytes that it may have.
- The shell passes the file to Package, which believes neither the server nor the download.

**What Package refuses**
- An index that the build key did not sign, that is longer than it may be, or that has expired. Without a clock that was set none is taken.
- An index with a lower number than one before it, or with another name than the first had at that address. Both are kept in `/Apps/known repositories` (`TwoCopies`). When they cannot be read, no repository is used.
- A package that is not exactly the one in the index, even when the build key signed it. After that it is checked like every package.

**What an update does.** `pkg update` installs what is newer than the installed apps and the drivers from the disk. After one that fails it goes on with the next. A driver that runs keeps its old version until `drv reload`. Drivers of the initrd are part of the system (#166).

**Limits**
- Removing a repository also forgets its number.
- Whoever can set the machine's clock back can make an expired index count again, but not an older one than the last.
- The server sees the machine's address and which packages it gets.
- There are no dependencies between packages.

**Tests.** `RepositoryTests` (host) changes each byte of an index, cuts it at every length, signs wrong texts, and loses power at each write of the list. `RepositoryCommandsTests` (host) covers the shell's side. `RepositoryTests` (integration, every architecture) adds a repository on the host, installs an app by name, updates it and a driver, and has a wrong package and an old, an expired, a changed and an oversized index refused.

## Drivers on the disk

**Which are where** (#80, plan §3, §8.1; the owner's choice, 2026-12-27). The initrd has the drivers that reach the disk, and the console, so that a machine whose disk cannot be read still has a shell: `pci`, `dt-platform`, `virtio-blk`, `nvme`, `ahci`, `fat32`, `ram-fs`, `uart16550`, `pl011`, `ps2` and `boot-framebuffer`. They are marked `[BootStart]`. `boot-clock` is there too: the first files that are written need a time. So are the tests' own drivers, whose scenarios have no disk. All others load from the system volume.

**`/System/Drivers/<name>/<architecture>/<n>.tar`** is a ustar archive with `drivers/<name>/driver.elf`, `driver.manifest` and `driver.elf.sig`, as the initrd has them. It is one file, so parts of two builds never meet.
- **The highest number** of six digits that passes every check is the driver. A new one is written under the next number and flushed, and the one before it stays. A loss of power while it is written leaves the older one in use.
- `build.sh` puts the drivers there as `000001.tar`, for each architecture built.

**Device reads them itself** (the owner's choice), with a capability to that directory that can only read.
- **A thread of its own** (`DiskDrivers`) waits for the volume, since Device runs the drivers that the volume needs. Neither the worker nor the thread that serves calls ever waits for the disk.
- **The checks** are those of the initrd's packages, and that the driver has its directory's name. What Device checked stays in its memory, and Process gets the program from there. So what changes on the disk later does not matter, and a driver that crashes starts again without the disk.
- **A driver of the initrd** cannot be replaced from the disk: that is for system updates (#166).
- **Devices that waited** get their driver as soon as it is known. Their bus mastering is turned off first, in case firmware left them running. A Device that follows another turns it off for every device it finds, also without a driver (#169).
- Each one accepted or refused is in the audit stream.
- At most 8 MiB each, and 64 drivers in all.

**Installing.** `drv install <file>` (or `pkg install`) gives Package a `.dkpkg` with `kind Driver`. Package checks the package and offers the driver to Device (`CheckDriver`), stores it when Device takes it, and has Device use it (`UseDriver`). So nothing that Device refuses is on the disk. A version lower than the installed one is refused; the same one is taken, for a driver that was built again.

**`drv reload <name>`** reads the driver from the disk again, also one that was put there by other means, and swaps it: its devices are taken away, the old one stops, and the new one gets them. When nothing good is there, the one in memory is loaded again.

**What it does not do yet:** remove an installed driver, or go back to the one before it by a command.

**Tests.** `DriverStoreTests` (host) runs Package's and Device's part through FileSystem over memory, with a loss of power at every write. `DriverPackageTests` checks which drivers are where, and their signatures. `DiskDriverTests` (every architecture) installs, reloads and kills `virtio-console` in another version, and has five others refused; puts a good and a broken file on the disk from outside; and boots from a USB stick, for which there is no driver, so there is no system volume. `DeployTests` deploys a driver.

## Filesystem drivers

`fat32` and `ram-fs` (#76, plan §11; `src/User/Drivers/Fs`), both boot-start, with a process for each volume. `Fs/Shared` has what they share: a volume as bytes (`VolumeBytes`), and a thread that serves it and one that hands changes on after a second (`VolumeServer`).

**`fat32`** reads and writes FAT32 volumes with sectors of 512 to 4,096 bytes and clusters up to 128 KiB. FAT12, FAT16 and exFAT are refused.
- **What is on the disk is untrusted.** The boot sector must describe places on the volume that do not overlap. Every link and first cluster is checked where it is used, and chains and directories are bounded. When something is wrong, the request gives `DeviceError`, the log says so, and the volume is read-only from then on.
- **Names:** long ones up to 255 characters, found without regard to case (Latin, Greek and Cyrillic), also by their short name. Short names are read in code page 437. The characters that Windows refuses, and a dot or space at the end, give `InvalidArgument`. A file with the read-only attribute cannot be changed or removed (`MissingRights`).
- **Times** are UTC, in steps of two seconds. The access date is set when a file is written, not when it is read.
- **Order of writes.** File contents go to Storage at once. Changes to directories and the FAT stay in memory and are written as a group: clusters taken; links to them; directories; chains cut off; clusters freed. A barrier stands before each. A cluster that was freed is given out again only after that.
- **After a loss of power** at worst some clusters belong to nobody, a chain goes on behind its file's end, the two FATs differ, or a file that was being moved is there under both names. A name of more than 195 characters does not fit in one sector, so such a file may be left with only its short name.
- **The clean bit** is cleared before the first change and set by a flush, once no removed file is open. A volume that was not clean when mounted is used, its free clusters are counted again, and it stays marked. Nothing here repairs a volume: use `fsck.fat` or `chkdsk`.
- **Making a file longer** writes zeros to all of it, so a very large `SetLength` takes long, and holds up that volume.

**`ram-fs`** shows a ustar archive read-only: the initrd at `/Volumes/initrd.p0`. An archive with a bad path, header or size is refused whole. Links and devices in it are left out.

**Tests** (they need `mkfs.fat`, `fsck.fat` and mtools on `PATH`).
- `FatVolumeTests` (`tests/Analyzers/FileSystem/Fat`): random requests give the same as `MemoryTree` on eight geometries, and `fsck.fat -n` is content afterwards; Linux's files read back, and the other way round; a full volume; an I/O error at any request; 1,600 damaged volumes. `ModelVolume` keeps apart what a loss of power could leave at each moment, and each such volume is checked by `fsck.fat` and read again. Thirteen deliberate faults in the driver were each caught.
- `ArchiveVolumeTests`: archives from tar, hostile paths and 3,000 damaged archives.
- `FatTests` (the `fat` scenario, every architecture): two volumes that Linux made and filled, on virtio-blk and NVMe. One driver is killed; at the end both volumes are clean and every byte is as expected. The initrd's `init` has the build's checksum.

## Bus drivers

**The chain** (#52, #65, plan §8, D11; decided 2026-12-21 and 2026-12-23). At boot, Init calls `IDeviceManager.StartPlatform`.
- **With ACPI tables** the [ACPI subsystem](#acpi-subsystem) reports the devices of the firmware's namespace to Device. Init gives it a capability with the role `Firmware`: it can report nodes and describe their resources, nothing else.
- **Without them** Device makes the root node `bus:platform-dt`, whose resource is the kernel's copy of the device tree. That starts the platform driver, which reports the devices.
- **Then**, either way, the PCI host bridge among them (`bus:pci-host`) starts `pci`, which reports each function, and each device binds to its driver. The `devices` scenario skips all this, because its test bus carves edu itself.

Parts of it:
- **Firmware copies.** `HardwareCreate(root, Firmware, which)` gives a read-only memory object (`FirmwareCopies`):
  - for the ACPI tables, a directory (magic `DKACPI1\0`, a count, then an offset and length per table) followed by every valid RSDT/XSDT entry and the DSDT the FADT names;
  - for the device tree, the kernel's copy of the blob.

  A memory object cannot be shared (P4), so each bind of a platform node moves a fresh copy to the driver. `DeviceContext.Firmware` reads it (`MemoryObject.ReadAll`).
- **Match keys.** `[MatchBus(name)]` gives `bus:<name>` (1–32 of a-z, 0-9 and '-'), for nodes that stand for a bus rather than a device. `dk-manifest`, the manifest parser and DK2003 know it.

**Children and their resources.** A bus driver reports a child of a device it holds (`ReportChild`), describes each resource (`DescribeResource`: base and bytes, first port and count, line and trigger, requester id with DMA pages and MSIs, or a bus range), and commits it (`CommitChild`). Through the SDK this is `DeviceContext.ReportChild` and a `ChildBuilder`.
- **Carving.** Device carves each resource with the root, so the registry's refusals apply: RAM, the kernel's own devices, and anything already taken.
- **Checks under a host bridge.** A host bridge's bus range and ECAM window are kept as descriptions. A child's configuration page must lie in the window, and its requester id on the bus range. It gets an interrupt line only through the bridge's routes (#65): `pci` names the bus, device and pin (`ChildBuilder.PciInterrupt`), and Device gives the line that the firmware routed it to (`RouteInterrupt`), shared.
- **When a driver goes** (#65), Device turns the wired interrupt of its PCI function off, since the device may still hold a line that others use.
- **Refusals.** A refused resource is logged (`device: refused resource k (a, b) of node n`, with the `ResourceKind` and what describes it) and the child is bound without it.
- **Descriptions to drivers.** `GiveResource` carries each resource's description with it, so a driver knows the physical base behind a capability (`DeviceContext.TryDescribe`).
- **Children go with their parent.** Removing a node, or taking back what its driver held, removes the children first; a restarted bus reports them again.
- **Giving a range back.** `ReleaseResource` lets a driver give a range back: Device revokes and closes its carving and keeps the description. The next time a driver is bound to the node, Device carves it again (#156), so a reloaded pci gets its window back.
- **Without a driver.** A resource of a node that no driver matches is only described. It is carved when one is bound.

**`dt-platform`** (`src/User/Drivers/Bus/DtPlatform`; `FdtReader`, `DtDevices`).
- **What it reports:** every enabled node with a `compatible`, under the root or a `simple-bus`, interrupt controllers excepted. Its keys are `dt:<compatible>`. A node the firmware disabled is logged (`dt-platform: skipped …`), as edk2 disables arm64's PL031 and flash.
- **Registers:** its `reg` ranges, carried up through each `simple-bus`'s `ranges`.
- **Interrupts,** decoded by their controller:
  - the GIC's three cells: SPI n is line 32 + n, PPI n is 16 + n;
  - the APLIC's two;
  - the PLIC's one, level high.
- **PCI host bridges:** `pci-host-ecam-generic` is a `bus:pci-host` with its window and `bus-range`.

Device carves in pages, so devices that share a page get only one carving: on arm64's `virt` the virtio-mmio slots sit 0x200 apart, and all but the first in a page are refused.

**`pci`** (`src/User/Drivers/Bus/Pci`; `PciEnumerator`).
- **Enumeration:** every device on every bus in range, and every function of a multi-function device. Bridges are found but not walked: bus numbering comes later.
- **BAR sizing:** each type 0 BAR is sized by writing all ones with memory and I/O decoding off, then put back.
- **Giving the window back:** once enumerated, pci closes its ECAM mapping and releases the window, so each function's configuration page can be carved on its own.
- **What each function gets:**
  - keys `pci:vvvv:dddd` and `pci-class` at three lengths;
  - its configuration page;
  - its memory BARs, and on x64 its I/O BARs;
  - a grant for its requester id of 256 DMA pages and 8 MSIs.

  - its wired interrupt line (#65), but only without MSI and MSI-X, and only where the firmware routes it: at the device, or at a bridge above it, whose pin its own becomes.
- **Wired interrupts are off** in every function (command bit 10) until its driver turns its own on, so that none holds a shared line unserved.
- **Device trees:** `interrupt-map` is not read yet, so there a function without MSIs has no interrupt.

**Hot-plug** (#66, `PciSlots`). Somebody says when to look at a slot, or to empty it: the firmware, or the slot's own port (below).
- **Looking.** Device lends the driver one function's configuration page at a time (`OpenConfiguration`), also while a child has it. What went is removed by surprise. A card that replaced another is taken on a second look, after the removal, since it may need the old one's addresses.
- **Addresses.** A new function's memory BARs get free addresses in its bridge's windows, which the firmware reserved at boot: the largest first, each in pages of its own, and prefetchable ones in the prefetchable window when they fit. The bridges above are then told to pass memory on. A card without room is logged and not used.
- **Emptying.** Every function in the slot goes, and what is behind a bridge in it, in order: the driver hears of it before it loses the device.
- **Not there:** I/O BARs of new cards, bridges plugged in, and cards on the host bridge's own bus.
- **Whose driver has the page** (#159). The kernel maps a configuration page only once at a time, so `pci` cannot look at a function while its driver has the page mapped. Before `pci` looks at a slot, Device therefore asks the driver of each function in it (`IDriverControl.HasDevice`), and removes by surprise what has gone. The SDK answers for the driver: the page reads all ones, or a memory BAR has lost its address, as after a swap. The firmware has to say that there is something to look at: a card that is pulled out without a word is noticed only then.

**Native hot-plug** (#72, `PciePort`, `HotPlugPorts`). The system deals with the slots itself where `_OSC` handed them over, or where there is a device tree (`ResourceKind.NativeHotPlug` on the host bridge). Elsewhere the firmware does, so that no slot has two masters.
- **Ports.** `pci` reports each port with a hot-plug slot as a device of its own (`bus:pcie-port`), which comes back to it with the port's configuration page and one MSI. One thread serves them all, through one notification with a bit for each. Without MSIs it looks once a second.
- **A card that comes** gets power, its link has 1 s to come up, and it has 100 ms to settle. Then Device has `pci` look at the slot (`SlotEvent`), behind any removals under way.
- **A card that goes**, or whose presence or link changes at all while it is in use, is gone: it may be another card by now. The slot loses its power for at least 1 s, and what was in it is removed by surprise, without reading it.
- **The button** asks for an ejection. There are no five seconds in which a second press cancels it.
- **Tests.** `PciePortTests` (host) runs a simulated port with a slow controller, bounces, swaps, and 500 random sequences. `AhciTests` and `NvmeTests` (`tests/Analyzers/Block`) have disks and namespaces come, go and change in random order while each is written to, and check that no write is on a disk its client was not given. `HotPlugTests` boots the `hot-plug` scenario with native slots on every architecture and with the firmware's on x64. A virtio-blk disk and an NVMe drive are plugged in, taken out by the button, by an administrator and (native) by surprise during writes, and plugged in again, while another disk stays in use. The host compares every byte after each orderly removal. Once, the disk refuses a write, and has to stay. The firmware's slots have no surprise removal in the test: QEMU tells the guest nothing (#159).

**Orderly removal** (#72, plan §8.2). An administrator (`IDeviceManager.Eject`; `drv eject` in the shell), the firmware and a slot's button all take one path, in Device.
1. Every disk in the slot is marked as leaving. Storage sees it in `NextPublished`, has FileSystem let go of its volumes ("FileSystem subsystem"), writes its cache out, takes no more writes, ends the volumes, and answers with `ReleaseBlockDevice`. Device's worker goes on with other work meanwhile.
2. When FileSystem or Storage cannot write everything, or takes longer than 30 s, everything stays in use and whoever asked is told.
3. The slot's functions are removed in order, and then the driver hears `EjectEnded` and takes the power off.

A function says which slots it sits in (`ResourceKind.Slot`), and whether its bus driver can empty them. An administrator's ejection takes the nearest thing that comes out: a disk by itself where its port allows that, otherwise its controller's card with every disk on it. Where the firmware owns the slots, only the firmware starts one.

**`xhci`** (#81, `src/User/Drivers/Bus/Xhci`; xHCI 1.2c in `research/index.md`) drives USB host controllers, `pci-class:0c:03:30`. It is loaded from the disk. It brings up what is plugged in, also behind hubs, and is the bus that the class drivers' devices are on ("USB bus" below).
- **One thread for each controller** does everything, one command at a time, while transfers go on beside it. It waits for the controller's MSI. Where there is none it looks every millisecond while it waits for something, and every 8 ms otherwise.
- **Taking over:** the firmware has 1 s to let go, and its SMIs are turned off either way. Bus mastering stays off until the controller was reset, as for the disks (#169).
- **A device** has to stay plugged in for 100 ms. Then its port is reset, unless it is a USB 3 port that is on already, and the device gets a slot and an address, is asked for its descriptors, and is configured. Then the log has the port, the vendor and product, and the speed: `port 5: 0627:0001, high speed`.
- **A device that does not work** is tried three times, then left alone until something is plugged into the port. A USB 2 port is turned off after each try, so that the device cannot answer in place of another that has no address yet. That also holds for one that takes the controller down with it.
- **A change that comes while another is acknowledged** has no event of its own, so a port is read again after its changes are acknowledged. `usb-hub` does the same.
- **When a device goes,** or its port turns off, its slot is given back. There are at most 32 slots.
- **Memory:** pages are allocated eight at a time, since each allocation costs a capability, and are used again. The grant's 256 pages are for everything: a device takes two and one for each endpoint, a transfer one for each 4 KiB while it is under way. A transfer that gets none ends with `QuotaExceeded`.
- **A controller that fails** (a command without an end within 5 s, a host error, an answer to something nobody asked) is reset and set up again; after three resets in a row without success it is not used any more. Its memory is used again only after a reset.
- **Lost events:** once a second the ports' change bits are read.
- **Speeds** are the standard numbers of the Supported Protocol capability. A controller's own table of speeds is not read.

`XhciTests` (`tests/Analyzers/Usb`) runs it against a simulated controller that notes every breach of the specification: both sizes of contexts, firmware that lets go late or never, devices that fail at each step, swaps, lost events, and registers full of nonsense. `XhciTests` (`tests/Integration`) boots every architecture with `qemu-xhci`, with and without an IOMMU: a keyboard and a storage stick from the start, a mouse that is plugged in and pulled out ten times, and the driver killed. No real controller has been tried.

**USB bus** (#82). `xhci` reports each interface of a device as a child of the controller, also behind hubs, with the keys `usb:vvvv:pppp` and `usb-class:cc:ss:pp`. Device picks the class driver, from the disk where needed, and gives it a session to that one interface (`ResourceKind.UsbInterface`, `DeviceContext.UsbInterface`, `IUsbInterface`), which it takes back when the driver goes.
- **Configuration.** The first configuration is used, unless it has only its maker's own protocol, or Microsoft's RNDIS, and another has not (#87). Of each interface the first setting is used. An interface for communication comes with the one for its data, which its union descriptor names, as one child with one driver. If that one has endpoints only in another setting, they are configured, and the driver turns the setting on and off. `UsbConfiguration` checks every length: one that does not fit makes the device one that does not work, and an endpoint that breaks the rules for its speed is left out. Isochronous endpoints, any more settings and streams are not supported, nor are configurations over 4 KiB.
- **Transfers.** No call waits for a device. A transfer of up to 64 KiB is handed in with its memory, a notification says that some have ended, and `NextEnded` gives them back; there are at most eight for each interface. One thread serves the interfaces of all controllers and hands the work to each controller's own.
- **Errors.** `DeviceError` is a stall, `TimedOut` any other failure or a transfer that was given up. After an error a bulk or interrupt endpoint refuses everything until `ClearHalt`, which resets both sides' packet count, also of an endpoint that had not halted. Requests recover by themselves. Behind a high-speed hub its translator's buffer is cleared too.
- **What is not allowed** (`UsbRequest.IsAllowed`): anything to another interface or its endpoints, and any standard request that changes how the device is set up, but for the setting of its data interface. Class and vendor requests to the device as a whole need it to have a single interface.
- **A new driver** for the interface starts anew with `Open`: what the one before began is given up, and what was behind a hub is removed. Its endpoints are stopped and emptied, and cleared only if they had halted (#177): some devices refuse that, and go on being used.
- **Going away.** What is behind a hub goes first, the furthest first. Every call is then `DeviceRemoved`.

**`usb-hub`** (`src/User/Drivers/Bus/UsbHub`) looks after a hub's ports: it gives them power, reads the status endpoint, waits until a connection has lasted 100 ms, resets the port, and tells `xhci` what is there. One thread for each hub.
- **`xhci` checks each claim:** the port's number, a speed that the hub can have, and at most five hubs in a row.
- **The address.** Only one USB 2 device at a time may be without an address, over all ports of the controller. A hub's driver reserves it for one port before it resets that (`ReserveAddress`), for at most 5 s. Unless the device comes up, `xhci` itself turns the port off, also when the hub's driver was killed meanwhile.
- **A device that does not work** is tried three times, as on the controller's own ports.
- **USB 3 hubs** are told their depth first, and their ports come on by themselves. A link that did not come up gets a warm reset.
- A hub with a translator for each port is used as if it had one. A hub that is part of a device with other interfaces is refused.

`UsbLink` (`src/User/Drivers/Bus/Shared`) is the class driver's side: requests that wait, and transfers beside them. `UsbWorkers` has a thread for each device. A driver of USB interfaces has the quotas that disk drivers have.

**`usb-hid`** (#83, `src/User/Drivers/Input/UsbHid`; HID 1.11 and the usage tables in `research/index.md`) drives USB keyboards and mice, with the boot subclass and without. It is loaded from the disk when the first one appears, and feeds Input as `ps2` does.
- **`HidLayout`** reads the report descriptor, which is untrusted: at most 4096 bytes, 256 fields, 32 collections in each other, and 1024 bytes for a report. One that breaks a rule is not used. Only fields in a keyboard's, keypad's, mouse's or pointer's collection are kept, so a gamepad does not move the pointer.
- **Boot protocol:** a boot keyboard or mouse whose descriptor cannot be read or used is told to use it. Its two layouts go through the same decoder.
- **`HidDecoder`** compares each report with the one before and tells Input what has changed. What is held is kept for each report id, so a mouse's report does not let a key go. With `ErrorRollOver` the held keys stay.
- **Nothing stays held** when a device goes, when a transfer fails (its report may have been the release), or when the driver is stopped. A driver that is killed cannot do so, as with `ps2`.
- **Pointer:** five buttons, a wheel each way, relative motion, and absolute positions scaled to 0 to 32767. HID counts the wheel forward and Input backward.
- **Not there:** lights, media and power keys, fine wheel steps. The keypad's codes go to Input, but the keymaps have no characters for them.

Tests: `HidReportTests` and `HidDriverTests` (`tests/Analyzers/Usb`) have layouts as devices write them, every limit, 40,000 damaged descriptors with random reports, and the driver on the real `xhci` code. `UsbHidTests` (integration) types on QEMU's keyboard and moves its mouse on every architecture, with and without an IOMMU, on the controller's ports and behind a hub, and after `usb-hid` and `xhci` were killed. x64 runs without a PS/2 controller there. In the `shell` scenario `device-tests` writes what the pointer does to the log. No real keyboard or mouse has been tried, and tablets only on the host.

**`usb-storage`** (#84, `src/User/Drivers/Block/UsbStorage`; Bulk-Only Transport 1.0 and Seagate's SCSI reference in `research/index.md`) drives USB sticks, disks and card readers: interfaces of class 8, subclass 6, protocol 50h. It is loaded from the disk when the first appears, and publishes an `IBlockDevice` for each medium, so that Storage and FileSystem treat it as any disk.

- **Transport** (`BulkTransport`): one command at a time, as command, data and status. A stall is cleared; anything else out of order, such as a wrong tag, leads to the reset recovery of §5.3.4. What the device says it left out does not count as moved, and a read or write that is not whole has failed.
- **Commands** (`ScsiUnit`): a request is tried three times, within 30 s. A unit that is getting ready is waited for. READ and WRITE (16) are for blocks past 32 bits only.
- **Flush** is `Ok` from a device that does not know SYNCHRONIZE CACHE, as many sticks do not; the log says so once. What such a stick keeps in a cache of its own is lost with its power.
- **Media that change:** a unit that says its medium is removable is looked at once a second. When a medium may have been changed, its disk is gone for good. The device says it once only, in the answer to whatever comes next. So after a command whose answer was lost it is asked for the reason before anything is tried again, and when that is lost too, the medium is taken to be another.
- **Ejecting:** `drv eject <disk>`, by its name in `devices` such as `usb-storage.0`. Storage writes everything and lets go, and the unit is stopped. It is then left alone until its medium is changed or it is plugged in again.
- **No DMA memory:** the data goes to `xhci` in a memory object, and `IDisk.Data` is a span.

Not driven: UAS (such devices offer bulk-only too), CD drives, and blocks above 4096 bytes. Starting the system from a stick is #136.

Tests: `StorageDriverTests` (`tests/Analyzers/Usb`) has a simulated stick and card reader that check the order of the steps and go wrong at each, a comparison with a model while one command in eight fails, and cards that are changed in the middle of a write. `UsbStorageTests` has QEMU's `usb-storage` on every architecture, with and without an IOMMU, beside a USB keyboard and mouse: hot-plugged at USB 3 speed and at full speed behind a hub, written through the shell, ejected and compared by the host, its drivers killed, and pulled out during a copy. No real stick has been tried.

**Network cards** (#86, plan §12) are published as an `INetDevice` (protocol 001Bh), for the Network subsystem alone: Device gives a session, and tells who comes and goes, only to a caller with `ServiceRoles.Network`.

- **Batches:** frames go both ways in memory objects of at most 64 KiB, which are moved and never shared. A batch begins with a table of 128 entries of 16 bytes: place (4) and length (4) of the frame, flags, start and place of the checksum, and size of the segments (2 each). The frames are behind it. `NetBatch` (`src/User/Drivers/Net/Shared`) reads and writes it for both sides, and believes nothing that is in it.
- **Calls** never wait. `Send` hands in a full batch and `Receive` an empty one, up to 16 of each; `NextEnded` gives them back. A driver without room for a batch says `QuotaExceeded`, and the next one may do (#181). A signal says that there is something to fetch, or that the link changed.
- **`NetSession`** is a driver's side. Its thread calls `TryTake` when the card has room, `Received` for each frame that arrived, and `EndReceiving` once there are no more. A frame that is not well-formed, or asks for an offload that was not offered, is left out and counted; one that arrives while the client gave no memory is dropped and counted. While the client has batches to fetch, the next one goes on being filled.

Tests: `NetSessionTests` (`tests/Analyzers/Net`), with a client that goes through the real messages: every limit, 40,000 damaged tables, and four comparisons with a model while client and driver take turns at random.

**Drivers of network cards** (#87, `src/User/Drivers/Net`) share `NetDriver`, which gives each card two threads: one serves its client, the other (`NetWorker`) moves frames when the card or the client's calls wake it (`INetSignal`: for PCI cards, `NetCardDriver`, an interrupt). A card without an interrupt is looked at every 2 ms. One that breaks its rules, or has not sent anything for 5 s that it was given, is started again, at most once in a second, and the log is told once in a minute; what it had is lost, as frames may be.

- **`virtio-net`** (VIRTIO 1.2 §5.1): one queue each way of up to 128 pieces of 2 KiB. It offers checksums both ways, and TCP segmentation where the device does and its queue has the full size; such a frame goes in up to 32 pieces. An MTU above 2014 bytes is refused.
- **`e1000e`** (Intel 82574, `8086:10D3` and `:10F6`): a ring each way, 256 buffers for receiving and 128 descriptors for sending, with an MSI at most 20,000 times a second. It offers checksums both ways, and no segmentation: the card can then send wrong data with a right checksum (Intel's specification update, erratum 17). Also from there: only a reset ends receiving (18), the cause of an interrupt is read while none is enabled (12), and the card's link does not sleep (25). The driver fills in the checksum of a frame shorter than 60 bytes itself: QEMU's card counts what fills the frame up as part of the segment (#182). It cannot keep the port above from letting its side sleep, which can hang the card on some boards (20). Without a link, frames are dropped.
- **`usb-net`** (`usb-class:02:06:00` and `:02:0d`; ECM 1.2 and NCM 1.0): USB network adapters, which are not only their maker's own. ECM has a transfer for each frame, two on their way each way; NCM has blocks of up to 16 KiB with up to 32 frames, laid out as the adapter asks. `BlockReader` checks every place and length in a block. The address comes from the adapter's string. The link is up until the adapter says otherwise, as some never say. It has no offloads.

Tests: `VirtioNetTests`, `E1000eTests` and `UsbNetTests` (`tests/Analyzers/Net`) with simulated cards and all their faults, the last on the real `xhci` code; its NCM adapters lay out blocks in several ways, and 180,000 damaged blocks are read. `NetCardTests` on every architecture, with and without an IOMMU: the test is at the other end of the cable, through QEMU's `stream` network, and sends every frame back inverted; the guest compares every length from 14 bytes to the MTU, also after the driver was killed and reloaded and the card pulled out and put back.

Tests: `UsbConfigurationTests`, `UsbTransferTests`, `UsbHubTests` and `HubDriverTests` (`tests/Analyzers/Usb`) run the class driver's calls, `usb-hub` and `xhci` together against simulated devices, hubs and the simulated controller. That one checks both sides' packet counts, routes, translators, and that no two devices are without an address. `XhciTests.AKeyboardBehindAHubComesAndGoes` (integration) plugs a hub and a keyboard into a running system on every architecture, with and without an IOMMU; replugs the keyboard ten times; kills `usb-hub` and `xhci`; and pulls the hub out with the keyboard behind it. QEMU's hub is a full-speed one, so faster hubs are tested only in simulation, and so are bulk transfers until #84.

**Tests.** `BusTests` (integration) boots `buses` with edu on x64, on arm64 with ACPI and with the device tree, and on riscv64. The chain runs from the platform driver to pci to edu-driver, and `device-tests` (a client only) reaches edu through a session. On x64 the RTC and the i8042 are reported. `BusDriverTests` (host) covers:
- the ACPI copy's MCFG and FADT, and malformed copies;
- a device tree with translated registers, GIC and simple-bus interrupts, a disabled node and a host bridge, and an unterminated tree;
- enumeration over a simulated ECAM: functions, multi-function devices, a bridge, and sizing 32-bit, 64-bit and I/O BARs, with the registers put back.

## Device drivers

**The first drivers** (#55, plan §8; decided 2026-12-21). Each is safe C# and signed, with its hardware logic in a class that uses only `RegisterBlock`, so host tests drive it against simulated registers.

**Feeding the subsystems.** Init gives Device badged capabilities to Input and Time (as a source) and Console (as admin), made with `Endpoint.ForSharing`, which adds Duplicate (`IDeviceManager.UseServices`, Init only, once). A driver's manifest names what it feeds:
- `[Feeds(DriverFeeds.Input | DriverFeeds.Time | DriverFeeds.Console)]` writes `feeds = input, time, console`;
- the manifest parser refuses an unknown name, and `dk-manifest` an unknown bit.

With each device, Device gives the driver a copy of exactly those capabilities (`ResourceKind.Service`, index 0 Input, 1 Time, 2 Console). The SDK reads them with `DeviceContext.Input`, `Time` and `Console`. Two SDK helpers are shared by every driver of a kind:
- `SerialConsole.Attach` serves `IConsoleDevice` on a thread and attaches it to Console;
- `RealTimeClock.SetUtc` gives Time the time read.

**Driver quotas.** Device starts every instance with 8 MiB, 8 threads, 64 capabilities (32 until #60) and CPU weight 16, carved from Process's pools. The driver of a volume (#76), of a bus or of network cards (#181) has 16 MiB: clients hand these much memory, their heap grows by 4 MiB before it is collected, and a call to a driver without room comes without its memory. Init gives Process CPU weight 896 (of Init's 1024) and 7,424 capabilities (#78). When a device is removed, the SDK closes every capability its context still holds (`DeviceContext.CloseAll`): the grant, the subsystems it feeds, and its Log writer and Config section, which Device does not revoke. With the service-sized default (weight 64), Process's weight ran out after three drivers. When a carve fails, the loader now says what was asked and what was left.

**UARTs.** The kernel keeps the UART it logs to, so the drivers drive the others.
- On riscv64 the kernel also reserves the UART the device tree's `/chosen` `stdout-path` names (a path or an alias), where SBI's console writes (`FirmwareConsole`).
- **`uart16550`** (`dt:ns16550a`, `dt:ns16550`, `pci-class:07:00:02`, `acpi:PNP0501`):
  - takes ports or MMIO;
  - sets 8N1 with FIFOs and no interrupts;
  - with ports, sets 115200 baud (divisor 1 on the PC's 1.8432 MHz clock); with MMIO, keeps the firmware's rate, since the clock is not known;
  - transmits only.
- **`pl011`** (`dt:arm,pl011`, `acpi:ARMH0011`): disabled while it changes, then 8N1 with FIFOs and transmit on. QEMU's boards have no second PL011, so it is tested on the host only.
- QEMU's `pci-serial` has only an I/O BAR, so `uart16550` is tested on x64. OVMF also prints its boot console on that port.

**Clocks.** Each sets Time's UTC at `AddDevice`. Every one takes its clock to hold UTC.
- **`cmos-rtc`** (`acpi:PNP0B00`, x64; `CmosClock`):
  - waits out an update in progress, then reads until two reads agree, so a rollover cannot tear the time;
  - decodes BCD or binary, and 12 or 24 hours, as status B says;
  - takes the century from register 0x32;
  - converts with `CivilTime` (days from the civil date).
- **`pl031-rtc`** (`dt:arm,pl031`): the data register's seconds. Under UEFI, edk2 disables the PL031's node to keep it for its runtime `GetTime`, and dt-platform skips disabled nodes. So it binds only where the device tree leaves the PL031 enabled.
- **`goldfish-rtc`** (`dt:google,goldfish-rtc`, riscv64): nanoseconds, low word first, which latches the high word.
- **`boot-clock`** (`bus:boot-clock`): Limine's date at boot (the firmware clock's UNIX seconds), plus the monotonic time since boot. Device makes its node when the kernel has a date (`HardwareCreate(root, Firmware, 4)`: 16 bytes, magic `DKBT1`, then the seconds). It is arm64's only clock under UEFI. It only seeds UTC (`ITime.SeedUtc`, #142): edk2 on riscv64 has no clock and reports the same fixed date every boot, so a real clock's `SetUtc` always wins and a seed never replaces it. `ITime.Source` says whether UTC came from a seed or a clock, and device-tests waits for the source it expects.

**`boot-framebuffer`** (`bus:boot-framebuffer`).
- **The node:** the kernel keeps Limine's first framebuffer (`HardwareCreate(root, Firmware, 3)`: 56 bytes, magic `DKFB1`, then the physical base, width, height, pitch, bits per pixel, memory model, and each colour's mask size and shift). Device carves the framebuffer's pages and makes the node.
- **Checks:** RGB, 16, 24 or 32 bits per pixel, a plausible size, a pitch that holds a row, masks inside the pixel, and the whole framebuffer inside the carved region at the described base.
- **`IDisplayDevice`** (protocol 0x000A): `Geometry`, `Colours` (each colour's size and place in a pixel) and `Take(out region, out start)`. `Take` first revokes what it gave before, then gives a copy of the region's capability (`DeviceContext.TakeRegion`): one holder at a time, and none once the driver has ended. The driver never maps the region and draws nothing.
- **Who gets it:** a driver that provides `IDisplayDevice` publishes for `ServiceRoles.Display` alone (`IndexedDriver.ClientRole`). Whoever could draw could show a false trusted prompt, so an admin is refused too. Only such a driver's MMIO regions carry `Duplicate` and `Revoke`.
- QEMU's std VGA (x64) and ramfb (arm64, riscv64) are not PCI devices the driver drives: on x64 the VGA's BAR is the framebuffer, so pci's report of it is refused a carving.

**`ps2`** (`acpi:PNP0303`, x64; `I8042`, `ScanCodeSet2`, `MousePackets`).
- **Controller bring-up:**
  1. disable both ports and flush;
  2. turn interrupts and translation off;
  3. self-test (0x55), then write the configuration again;
  4. find the second port, test each port's interface;
  5. reset the devices. Every wait gives up after 1000 pauses of 1 ms.
- **Keyboard:** reset, scan code set 2, scanning on. Set 2 is decoded untranslated: `E0` starts an extended code, `F0` a release; Pause's `E1` sequence and Print Screen's fake shifts are swallowed.
- **Mouse:** reset, then the IntelliMouse knocks. Sample rates 200, 100, 80 give id 3 (a wheel), then 200, 200, 80 give id 4 (five buttons); QEMU's mouse answers 4. Packets are 3 or 4 bytes, kept in step by bit 3 of the first byte. y is turned to grow downwards, and a positive wheel step scrolls down.
- **Interrupts:** a thread per line (1 and 12). Both lines share the data port, so whichever thread wakes drains every byte under a lock and routes it by the status register's second-port bit. `IInput` now documents the button numbers (0 left, 1 right, 2 middle, 3 and 4 the side buttons) and the wheel's sign.

**Buttons, batteries, adapters and thermal zones** (`src/User/Drivers/Acpi`, #67). They have no hardware of their own: each asks the ACPI subsystem through its handle.
- **`Shared/WatchedDriver`** is what the four have in common. One thread refreshes each device after a notification and when its time has come. Another one per device serves its interface with the last reading, so no client waits for firmware code. While the ACPI subsystem restarts, the last reading stays and the driver asks again each second.
- **`acpi-button`** (`acpi:PNP0C0C`, `PNP0C0E`, `PNP0C0D`, and the fixed buttons; `IButton`): counts presses, and reads a lid. Power acts on a press of the power button (#79).
- **`acpi-battery`** (`acpi:PNP0C0A`; `IBattery`): state every 30 s and when notified. The description (capacities, cycles, model) is read again when the firmware says it changed (0x81) or a battery was put in.
- **`acpi-ac`** (`acpi:ACPI0003`; `IAcAdapter`): plugged in or not.
- **`acpi-thermal`** (`bus:thermal-zone`; `IThermalZone`): reads the temperature and every limit each time, since the firmware may move them: every `_TZP`, between 1 and 60 s, or every 10 s without one.
  - The fans of a level run while the temperature is at or above its `_ACx`.
  - If the temperature, or a level's limit, cannot be read or makes no sense (below -50 °C or above 200 °C), those fans run.
  - The passive, hot and critical limits are logged and published. Nothing slows the processors (M15) or shuts down (M11) yet.
  - Fans stay as they are while the driver is stopped or restarts.
- **`acpi-events`** (`acpi:ACPI0013`, #69) is not one of the four and publishes nothing. It has a thread per interrupt of an event device, which asks the ACPI subsystem to run the firmware's method and then acknowledges.
  - A level-triggered line stays masked until its method has run.
  - While the ACPI subsystem restarts it asks again each second, so an event waits rather than being lost.
  - An interrupt without a method, or with more than 1,000 events in a second, is given up and logged.
- **Threads.** With 8 threads a driver can publish six devices. A thermal zone past that is not published, and its fans are still controlled.
- **Not there:** fans with speeds (`_FSL`, `_FPS`), battery alarms (`_BTP`), charge limits, and telling clients of changes without being asked, which comes with the Power subsystem (M11).

**Tests.**
- **`EventLineTests` (analyzers)** runs `acpi-events`' logic: order, a restart, a storm, removal. `EventDeviceTests` (host) covers which method a line gets, and `PlatformEventTests` presses the power button and plugs a card in on x64 and arm64, also after the ACPI subsystem was killed.
- **`AcpiDriverTests` (analyzers)** runs each driver's logic against a fake ACPI subsystem: limits, sensors that fail, a battery that leaves, and a restart of the subsystem. **`PowerDriverTests` (integration, x64)** gives QEMU a firmware table with a battery, an adapter, a lid, a thermal zone and a fan that change every eight seconds. It checks each driver, the `power` command, and all of it again after a driver and the ACPI subsystem were killed. No such device was tried on a real machine.
- **`DriverTests` (integration)** boots the `drivers` scenario on x64, arm64 (device tree) and riscv64, with QMP on a Unix socket (`Infrastructure/Qmp`):
  - the clock driver set UTC within 5 minutes of the host's;
  - a screendump shows the red, green and blue squares device-tests drew through `IDisplayDevice`;
  - on x64 also: a Console write reaches the second UART's file; ps2 finds the keyboard and a five-button wheel mouse; and keys (`d`, `k`, Enter), motion, a left click and a wheel step typed through QMP reach a Console line and an Input subscriber.

  On arm64 and riscv64, device-tests holds the machine 5 s after drawing, so the screendump is taken before it ends.
- **`DeviceDriverTests` (host)** covers:
  - each UART's register sequence;
  - CMOS decoding, a torn read and an endless update;
  - civil-date conversion;
  - the date at boot;
  - framebuffer descriptions, pixel packing and clipping;
  - set-2 decoding, Pause and fake shifts;
  - mouse packets and resynchronisation;
  - the i8042's bring-up, mouse detection and a failed self-test.
- **Manifest tests** cover `feeds`.

**Disks** (#70, plan §8.0, §11). `virtio-blk` (`pci:1af4:1042` and the transitional `1001`), `nvme` (`pci-class:01:08:02`) and `ahci` (`pci-class:01:06:01`), in `src/User/Drivers/Block`, all boot-start, publish each disk as an `IBlockDevice` (0x0014): `GetGeometry`, `Read`, `Write`, `Flush`, and `Barrier` (#71), which here is a flush.
- **Data** moves in a memory object that the driver gives back with the reply, whatever the outcome. The driver copies it (`PageBuffer`, in the runtime) to or from DMA memory of its own, so a device never learns the address of anyone else's memory. A request takes at most `maxBlocks`: 128 KiB for virtio-blk and NVMe, 64 KiB for AHCI, less if the device says so.
- **Who may open one:** only a caller with `ServiceRoles.Storage`. Device refuses everyone else, admins included (`MissingRights`).
- **One request at a time** for each disk, and for each NVMe controller. Interrupts are MSI or MSI-X; without them the driver polls every millisecond. Wired lines are not used.
- **Controllers with several disks:** NVMe namespaces and AHCI ports are child devices (`bus:nvme-disk`, `bus:ahci-disk`) that Device gives back to the same instance. They are looked for on a thread, since a disk can take 30 s to spin up and `AddDevice` has 10 s.
- **Failures.** Success is only what the device confirmed: a short read is `DeviceError`. A request without an answer ends after 30 s (a flush after 60 s) as `TimedOut`; the device is then reset before its memory is used again, and if that fails the disk gives `DeviceError` for good. After a link reset AHCI compares the disk's serial number, model and size, so another disk on the same port is never taken for the first.
- **Disks that come and go** (#72). A controller's thread goes on after the first look: `WaitForChanges` gives the disks that went, and once nothing uses those, the ones that came. A disk that comes back is a new disk; sessions to the old one stay dead (`DeviceRemoved`).
  - **AHCI** watches every port by its interrupt and once a second. Any change of the link that was not the driver's own reset means that the disk went. An ejected disk is put in standby and its port stopped, but the link stays up, since the link is what tells that the disk was taken out. It can be ejected by itself only from a port that the platform marks for hot-plug (PxCMD bits 18 and 21).
  - **NVMe** has the controller report changed namespaces (an Asynchronous Event Request), where it can. The driver looks for that event once a second and before every request. A namespace that the controller lists as changed is kept only if its size, format and unique identifier are the same; without an identifier it counts as another one.
  - **What remains:** the last look and the command are two steps. A disk that went *and* was replaced between them would get the command. No swap by hand is that fast, but a thread can be held up there, and no source that could be read says whether an AHCI controller would hold the command back.
  - **Not in a guest:** QEMU 10.2.1 hot-plugs neither SATA disks nor single namespaces, so both ran only against the simulated controllers. Real ones are #137's.
- **Not driven:** ATAPI, port multipliers, native command queueing, disks without 48-bit addresses, namespaces with metadata or blocks over 4 KiB, and IDE mode.
- **Quotas:** a driver that provides `IBlockDevice` gets 24 threads and 192 capabilities, since each disk has a thread, an endpoint, a Log writer and a Config section. Memory stays 8 MiB; about 4 MiB is used with three disks.
- **Bus mastering** is turned off by Device before it takes a PCI function's resources back, and for each function a bus reports that one of its drivers will take: after Device itself died, a device may still have the queues of the driver that was killed with it (#169). A bus reports all it has before the first of them gets a driver. The drivers turn it on only once they have reset the device. Between a driver's crash and that moment the device can still write to the DMA memory the driver had; the IOMMU (#73) closes that gap where there is one: a disk whose driver is killed in the middle of a request is refused the rest.
  - QEMU shows it: killing Device while its disks are busy often gives `virtio: zero sized buffers are not allowed`, a disk reading the queue of its killed driver in memory that was cleared since.
- **Tests.** `tests/Analyzers/Block` runs the three against simulated devices, with commands that never finish, wrong completions, short reads, a disk swapped for another, and engines that do not stop. `BlockDeviceTests` boots the `storage` scenario on every architecture with six disks, one read-only and one with 4 KiB blocks: `device-tests` reads the host's pattern, writes, sends bad requests, makes 1,500 requests to each driver, then kills and reloads each driver. The host compares every byte of the image files afterwards.

## IOMMU

**What a device reaches** (#73, plan P1). On a machine with an IOMMU, a device reaches the DMA memory that its own `DeviceGrant` gave out, and nothing else. The kernel programs the IOMMU (the owner's choice), so no process has to be trusted with it.
- **Start.** `Iommus.Start` runs once interrupts work and before any process does. It turns on every IOMMU that the firmware's tables name, and each refuses everything. A machine without one, or with one that cannot be used, boots as before, with a warning in the log.
- **Domains.** A `DeviceGrant` has a `DmaDomain`: page tables of its own, made when its first memory is. An IOMMU address is the physical address, so drivers change nothing.
- **Opening.** `DmaAlloc` opens the zeroed pages before the driver learns where they are. If there is no memory for the tables, nothing is opened and the call gives `QuotaExceeded`.
- **Closing.** When DMA memory has no users left, its pages are closed, and the IOMMU has confirmed it, before the frames are freed. That covers a driver that was killed, and Device too. Page tables wait for the same confirmation.
- **No answer.** An IOMMU that does not answer stops the kernel: memory that a device may still write to could not be given to anyone.
- **MSIs.** Where an IOMMU treats an MSI as any other write, the page it goes to is opened when the grant's first MSI is made. A device can therefore raise any interrupt in that page: interrupts are not remapped.
- **Refused accesses** are logged with the device, address and cause. One line stands for a run of equal ones, and after 32 lines or 65,536 faults the interrupt is turned off, so that a device cannot keep a CPU busy. The accesses are still refused.
- **Memory from the hardware root** belongs to no device, so none behind an IOMMU reaches it. Only tests make any.
- **Memory that the firmware reserved** for a device, such as the graphics unit's, stays open to that device all the time, and the log says so. The firmware's word is taken only for memory that the memory map keeps from everybody's use, and for up to 4 GiB in one range. Anything else stays closed, with a warning.

**RISC-V** (`RiscVIommu`). Found in the device tree as `riscv,iommu`; the PCI host's `iommu-map` says which devices are behind it. It uses first-stage tables in Sv48 or Sv39, a directory of up to three levels, and two queues of one page each. The form that is a PCI device (`riscv,pci-iommu`) is not supported, and the log says so.

**Intel VT-d** (`VtdIommu`). Found in the ACPI table `DMAR`. It uses legacy mode with second-stage tables of three or four levels, and the invalidation queue, whose end the kernel waits for.
- What firmware left on is turned off first, also interrupt remapping. Memory that firmware protected from all devices is released once the IOMMU refuses everything itself.
- Many client machines have units that do not look in the CPU's caches: every changed entry is then flushed from them.
- MSIs do not go through the page tables, so a device can raise any interrupt.
- Not covered: PCI segments other than 0, and devices behind a PCIe-to-PCI bridge, whose requests carry the bridge's id and are refused.

**Arm SMMUv3** (`SmmuIommu`). Found in the ACPI table `IORT`, whose root complex says which stream a PCI device is. It uses stage 1 only, with page tables in the CPU's own format, one context descriptor for each domain, and a stream table that grows by one PCI bus at a time.
- It refuses everything from the start, also while it is off. Addresses that a device says it translated itself are checked like all others.
- An MSI is a write like any other, so its page is opened as device memory.
- For some causes, such as a device without an entry, it does not say which address: the log then says "was refused an access".
- Not covered: an SMMU described by a device tree, one with stage 2 only, and one whose tables have fixed addresses. The log says so.
- Not covered either, and not logged: a table that gives all devices of a root complex one stream. All but the first are then refused.

**In QEMU.** `run.sh --iommu` gives the machine one. A virtio device goes past it unless it has `iommu_platform=on`; the SDK then accepts `VIRTIO_F_ACCESS_PLATFORM`.

**Tests.**
- `DmaDomainTests` (host) runs domains against an IOMMU in memory that keeps everything until it is flushed. It covers the order of closing and freeing, no memory at each step, and an IOMMU that does not answer.
- `RiscVIommuTests` (host) checks each word against the specification's figures, and damaged `iommu-map`s.
- `VtdTests` and `SmmuTests` (host) do the same for VT-d and the SMMUv3, and read damaged `DMAR`s and `IORT`s.
- `DmaTests` boots the `dma` scenario: `edu` tries foreign memory, a page that was given back, and copies without a grant. VT-d is also tried with tables of three levels and in caching mode. No guest has memory that the firmware reserved: that is tested on the host only. QEMU's IOMMUs look in the CPU's caches, so flushing entries from them has not been run against hardware that needs it.
- `BlockDeviceTests`, `VolumeTests`, `HotPlugTests` and `DriverSdkTests` also run with an IOMMU.

## Driver SDK

**Layers** (#53, plan §4, §8; decided 2026-12-21). Drivers are safe C#. Every pointer and every bounds check is in the trusted runtime (`src/User/Runtime/Hardware`). `DotKernel.Drivers` (`src/User/Sdk.Drivers`) wraps it safely.

| Runtime (trusted) | SDK (safe) | What it gives a driver |
|-|-|-|
| `MmioRegion`, `IoPortRange`, `IrqHandler`, `DeviceGrant` | | Handle types, like `Endpoint`; `ProgramOptions.Grant` passes them to a child |
| `RegisterWindow` | `MmioRegisterBlock` | Volatile 8, 16, 32 and 64-bit register access to a mapped region, uncached or write-combining |
| `PortWindow` | `PortRegisterBlock` | 8, 16 and 32-bit access to an opened port range, offsets from its first port (x86) |
| `DmaMemory` | `DmaBuffer` | `Span<byte>`, the physical address, `SyncForDevice` and `SyncForCpu`; since #61 aligned `Read16`/`Read32` and `Write16`/`Write32`/`Write64` for memory a device shares |
| | `Irq` | A wired line or a grant's MSI on a notification of its own: `Wait()`, `Wait(milliseconds)` (`TimedOut`), `Acknowledge()` |
| | `PciConfig` | Identity, the command register, BAR decoding, the capability walk, `EnableMsi` and `EnableMsiX` |

`DeviceContext.FirmwareObjects` (#67) gives a driver with `[Requires(DriverResources.Firmware)]` its handle to the ACPI subsystem. A call runs firmware code and can take seconds, so it is not made from `IDriver`'s methods, which Device waits for 10 s at most.

A driver may also implement `INotifiedDriver` (the firmware's notifications, #66), and a PCI host bridge's `ISlotDriver`. Device gets `NotImplemented` from one that does not.

`RegisterBlock` is abstract so §16's host implementations can stand in for hardware; `MmioRegisterBlock` and `PortRegisterBlock` are the two real ones. Since #61 `Irq` and `DmaBuffer` are abstract too.

**Host doubles** (#61, `DotKernel.Sdk.Testing`):
- **`HostMemory`** stands for physical memory. `Allocate` gives a `DmaBuffer`; `At(address, length)` is the device's side, and throws outside any buffer. Addresses start above 4 GiB, so a driver that drops an address's top half is found out.
- **`HostIrq`:** the test or the simulated device calls `Raise` or `Remove`.
- **`HostRegisterBlock`:** plain storage; a simulated device overrides `Reading` and `Written`. `Gone` takes the device away.
- **`SimulatedVirtioPci`** and **`SimulatedVirtioBlk`**: a modern virtio device and a disk with one queue (read, write, flush), with `VirtioFault` to misbehave on purpose.

**Widths** (#148). `RegisterWindow`'s reads are never inlined. The JIT narrows a volatile load to the bytes its caller uses, and many devices answer only accesses of a register's full width. `RegisterWidthTests` disassembles a driver on every architecture to check it.

**Failures.** The user corlib has no exceptions to catch, so a driver's bug ends its process (`RuntimeFailure`, exit 255), as an unhandled exception ends a .NET one:
- a register access outside its window, or a memory-mapped one not aligned to its width;
- a port outside its range, or a 64-bit port access;
- using a window or DMA memory after closing it.

What the kernel or the hardware refuses comes back as a `Status`: `QuotaExceeded` past a grant's allowance, `NotImplemented` without MSIs or ports, `TimedOut` from a wait.

**Addresses are never reused.** `RegisterWindow` and `DmaMemory` reserve their addresses from the page heap and never give them back. Closing gives up the capability, which unmaps the memory (#54). So a `Span<byte>` or an access that outlives `Close` faults, instead of reaching memory mapped there later. It costs only address space.

**Gone devices** (§8.2). `RegisterBlock.IsGone` is true once the capability behind it is gone (`CapInfo` fails). `PciConfig.IsGone` adds the PCI check: a vendor id of all ones. A plain register block reads nothing to decide, since a read can have side effects on a device's registers.

**Tests.** `PciConfigTests` (host) runs `PciConfig` against an in-memory function. `DriverSdkTests` (integration) boots `driver-sdk` on #54's five machines (x64, arm64 GICv3 and GICv2, riscv64 IMSIC and PLIC), with QEMU's edu device:
- kernel-tests, started as Init is (initrd and root), plays Device. It carves edu's configuration page, its BAR0, a `DeviceGrant` of 4 DMA pages and 1 MSI, and on x64 the CMOS ports.
- It starts `edu-driver` (`tests/UserPrograms/EduDriver`, safe, signed, boot-start) from the initrd's `drivers/edu-driver/driver.elf` with just those.
- `edu-driver`, through `DotKernel.Drivers` alone, checks:
  - edu's identity, liveness and factorial through `PciConfig` and `RegisterBlock`;
  - an MSI that arrives three times, times out when quiet, and a second refused past the grant;
  - a DMA round trip, a buffer refused past the grant's pages, and the pages coming back on `Close`;
  - on x64, the CMOS through a `PortRegisterBlock`.
- Then a read past BAR0, a misaligned read, and on x64 a port past the range must each end `edu-driver` with exit 255 before it prints that it carried on.

`user-notify` checks `NotifyWait`'s timeout.

## Virtio

**Scope** (#61; decided 2026-12-21, plan §21). The modern PCI transport and split queues of VIRTIO 1.2 (`research/index.md`), in the driver SDK, for the virtio-console driver now and M11's virtio-blk and virtio-net later.

- **`VirtioPciDevice`:** `Open(DeviceContext, …)` finds the common, notify and device configuration through the vendor capabilities, in whichever BAR they name. `Negotiate` resets the device, requires `VERSION_1` and accepts only the wanted features it offers. Then `UseMsiX`, `EnableQueue`, `Start` and `Notify`.
- **`Virtqueue`:** one split queue in one `DmaBuffer`. `Add` queues a chain, `Publish` shows it to the device, `TryTake` gives back a finished one.
- **The device is not trusted.** The driver keeps its own copy of what it queued and never reads the descriptor table back. A used entry with an unknown or idle id, or one longer than the chain's writable part, breaks the queue (`IsBroken`): the driver then stops using it. The capability walk is bounded.

**`virtio-console`** (`src/User/Drivers/Misc/VirtioConsole`, `pci:1af4:1043`, from the disk) drives one port, without `MULTIPORT`. It publishes `IByteStream` (0x000D): `Write` (at most 512 bytes a call), `Read` (`WouldBlock` when empty) and `Watch`, which signals a notification when bytes arrive. It uses an MSI where the platform has them, and polls otherwise. It is not a Console device: what arrives on it reaches only the client that opened it.

**Tests.** `VirtioTests` and `VirtioConsoleTests` (`tests/Analyzers`) run the transport, the queue and the console port against the simulated devices, including misbehaving ones. The `debug` scenario runs them against QEMU's `virtio-serial-pci` on every architecture.

## Debug subsystem

**What it does** (#61, plan §2, §16; decided 2026-12-21 and 2026-12-22). `src/User/Subsystems/Debug` speaks GDB's remote protocol on the first virtio console, for one running app at a time.

**Trying it.** Only the `debug` scenario starts it so far, because Init still ends after its boot sequence:

```sh
build/run.sh --arch x64 --scenario debug -- \
    -chardev socket,id=dkgdb,host=127.0.0.1,port=4444,server=on,wait=off \
    -device virtio-serial-pci,disable-legacy=on -device virtconsole,chardev=dkgdb
gdb-multiarch -ex "target extended-remote 127.0.0.1:4444"
```

| In GDB | |
|-|-|
| `monitor enable` | Asks the owner for developer mode; repeat it for the answer |
| `monitor apps` | The running apps, each with its id |
| `attach <id>` | Attaches and stops the app |
| `info threads`, `thread n`, `info registers`, `x/…` | Every thread stopped, its registers, memory |
| `continue`, Ctrl-C, `detach` | A fault stops the app first. `continue` then passes the signal on, which ends the app; `signal 0` tries the instruction again |

Not there: breakpoints, stepping, and writing registers or memory. GDB gets an error or "unsupported".

**Who may debug.** Process holds every program's capability, so it enforces developer mode, not the Debug subsystem, which reads an untrusted line:
- `EnableDebugging` asks the owner through the [trusted prompt](#trusted-prompt), on a thread of its own. It gives `WouldBlock` until the answer. The first answer stands until the machine restarts, and no answer is a no.
- `DebugApp(index)` and `DebugOpen(process)` work only after a yes, only for badge 5, and only for apps, which are what ApiNative started. A subsystem or driver is `NotFound`. An app can be open once.
- The answer, each open and each close go to the audit stream.
- Badge 5 can start nothing.

**How it stops an app** (`AppTarget`). It suspends threads until a whole walk with `ProcessThread` finds no new one, since a thread still running can start another. The app's exception port is Debug's own endpoint, and one thread receives there and holds a fault until GDB decides. The faulting thread is found by its pc and stack pointer, which the message carries.

**When Debug itself ends** with an app open, the app could stay suspended for ever. So before Init restarts Debug, `EndAllOf` with Debug's badge ends every app it had open.

**`GdbServer`** is pure, over `IDebugTarget`. `PacketReader` never holds more than 2 KiB of a packet. GDB leaving is not visible on the line, so a new `qSupported` stops a running app and turns acknowledgements back on. x64's x87 and SSE registers are described but given as unavailable; GDB refuses a description without the x87 ones.

**Tests.**
- `GdbServerTests` (`tests/Analyzers`): damaged packets, refusals, stops, faults, 20,000 random packets, and a real GDB per architecture against a made-up app.
- `DebugTests` (integration): on every architecture a real GDB is refused, then attaches, reads threads, registers and memory, and sees the app's fault; an interrupt sent by hand; Debug killed with an app open. On x64 the prompt's answer is typed through QMP, and a second boot checks that a no is final. On arm64 and riscv64 Init types it, as they have no keyboard driver.
- `kernel-tests debug-calls`: the two calls and their refusals.

## User faults

**Kill, don't panic** (#31; decided 2026-12-17, plan §21). Any trap from user mode that is not an interrupt or a syscall is a fault of the process it happened in: page faults (unmapped, permission, execute of non-executable), invalid and privileged instructions, breakpoints (there is no debugger yet), and the architecture's own (x64 #GP, #DE, alignment). `TrapDispatcher` clears the CPU's handling-a-trap mark and calls `ProcessFaults.Kill`, which logs `process <id> (<name>) killed by a fault in thread <name>` followed by the panic's trap and register lines (`Panic.WriteTrap`, `WriteRegisters`; no backtrace, since the kernel never walks a user stack), records the exit on the process (`Process.Exit`: `ProcessEnd.Faulted` and the `TrapInfo`), asks the process's other threads to exit, and ends the thread with `ProcessFaults.KilledExitCode` (all ones). The thread's trap frame and kernel stack go with it as with any exit, and whoever waits for the process destroys its address space, which frees every frame zeroed and gives the ASID back. x64's breakpoint gate is DPL 3, so `int3` in user mode raises #BP rather than #GP, as on Linux; every other gate stays DPL 0.

**Supervisor.** Until M7 brings IPC, the kernel supervises every process: the exit record is what M7 will send to the supervisor. When Init ends, `InitProcess` logs `init exited with status <n>` or `init was killed: <cause>`, then runs and joins a kernel thread to show the kernel still schedules work (`kernel still running after init ended`), and boot carries on; the reboot-on-Init-death policy arrives with supervision in M9.

**Tests.** `InitTests.ACrashInInitDoesNotTakeDownTheKernel` boots `init-crash` (Init's argument `crash`) on every architecture with 4 CPUs: Init's read through null is killed as a not-mapped read near 0, Init's end is reported, the kernel keeps running and boot ends with success, with no panic. That is the M6 exit criterion. `UserTests.AUserFaultKillsOnlyItsProcess` boots `user-faults` (`Hal/<Arch>/UserTest.S`): one process each for a read of an unmapped address and of a kernel address, a write to its own code, a jump to its data, an invalid and a privileged instruction, a breakpoint and a stack overflow into the unmapped page below its stack; each must end with the expected trap kind (and for memory faults the access, reason and address range), and after a second round the free-frame count must equal the first's.

## ASLR, syscall fuzzing and speculation

**ASLR** (#32, `Core/Elf/Aslr.cs`, pure; `Core/Boot/UserProgram.cs`). Every program the kernel starts gets a load base from `KernelRandom`, page-aligned in [4 MiB, 2^(N-3) − 1 GiB), so an image of up to `ElfImage.MaxSpanBytes` fits below 2^(N-3); and a stack top page-aligned in [2^(N-1), 2^N − 16 MiB), with the stack's guard page and TLS block below it. N is the user half's address bits (`IHalMmu.UserLimit`). Boot logs the entropy: `aslr: 47-bit user half, image base 31 bits, stack top 33 bits of entropy` on x64 and Sv48, 32 and 34 bits on arm64's 48, 22 and 24 on Sv39 (whole bits, rounded down). `UserProgram.Run(name, arguments)` is the one path that loads a program from the initrd as a process, runs it, waits, destroys its address space and frees the process; Init and the fuzzer both use it.

**Syscall fuzzer** (decided 2026-12-17: it runs in `build/test.sh`). `tests/UserPrograms/SyscallFuzzer` is a user program built like Init and carried in every initrd (`build.sh`'s `user_programs`). Its argument is `<seed> <calls>`; for each call it sets all six argument registers through the runtime's `dk_syscall6` stub. Numbers are a defined call other than `ThreadExit`, a small number, a random word, one of 2^63 and up, or one past the table. Arguments are random words, null, small values, kernel addresses, values at the edges of 38-, 47- and 48-bit user halves, pointers into its own stack and beyond it, and lengths around `DebugPrint`'s 512-byte limit. It prints its status counts (`fuzz: seed <s>, <n> calls, ok …, other <k>`) and exits with 0 only when every status was a defined one. Scenarios (`Core/Boot/FuzzScenarios.cs`):

- `syscall-fuzz`: seeds 1, 2 and 3, 20,000 calls each, one process after another; run by `HardeningTests` on every architecture with 4 CPUs in every `build/test.sh`. About 63 % of calls return `NotImplemented` and a third `InvalidSyscall`, since M6 implements three calls; the rest exercise `DebugPrint`'s checks. The outcome counts vary a little between runs because ASLR moves the pointers.
- `syscall-fuzz-random`: one seed from `KernelRandom`, logged (`syscall-fuzz-random: seed <s>`), and 500,000 calls: the opt-in long run, which `HardeningTests` skips unless `DK_FUZZ_LONG=1`.

**Speculative execution** (decided 2026-12-17; plan §21). The syscall boundary's measures are in place: the branch-free syscall-number clamp (Spectre v1, [Syscalls](#syscalls)) and the full register restore on return, so no kernel value reaches user mode. `IHalCpu.Speculation` reports what the CPU says about Meltdown and Spectre v2, and boot logs it (`Core/Boot/SpeculationReportWriter.cs`): x64 reads `IA32_ARCH_CAPABILITIES` (when CPUID.7.EDX[29] says it exists): `RDCL_NO` for Meltdown, `IBRS_ALL` for enhanced IBRS; AMD CPUs count as not affected by Meltdown, as on Linux. arm64 reads `ID_AA64PFR0_EL1.CSV3` and `CSV2`. riscv64 has no architectural reporting. Anything other than "not affected" is a `warning:` line naming #113, which owns KPTI and Spectre v2 controls. Under QEMU the x64 CPU is AMD (Meltdown not affected, no enhanced IBRS), cortex-a72 reports neither CSV bit, and riscv64 reports nothing, so each architecture shows at least one warning.

**Tests.** `HardeningTests`: two boots of `init` load at different bases and stack tops; `syscall-fuzz` leaves every architecture running with no panic and three clean fuzzer reports; the speculation lines; and the opt-in long run. `AslrTests` (host) checks the ranges, alignment and entropy for 38, 47 and 48 bits over 100,000 random values and the edges.

## Capabilities

**Capabilities are the only authority** (plan P1, #33). Every object a process can name derives from `Core/Caps/KernelObject`: endpoints, notifications, memory objects, address spaces (`AddressSpace`), threads (`KernelThread`), processes (`Process`), IRQ handlers, and the hardware ranges. `ObjectType` and `Rights` are in `src/Abi`, and their values are append-only like syscall numbers. Rights: `Duplicate`, `Transfer`, `Revoke`; `Read`, `Write`, `Execute` (memory); `Send`, `Receive` (endpoints); `Signal`, `Wait` (notifications); `Manage` (threads, processes, address spaces); `Bind` (IRQ handlers).

**Lifetimes.** A kernel object counts its references: one for its creator, one per capability naming it, one per lookup in progress. The last `Release` calls the type's `Unreferenced`, which frees it. `Scheduler.Join` now gives up the creator's reference instead of freeing the thread, so a thread or process a capability still names stays allocated.

**Tables and handles** (`CapabilityTable`, pure). Each process has one: slots that grow by doubling up to a limit (4096, the capability quota from #38), handed out from a free list. A handle is `generation << 24 | index`. Index 0 is never a slot, so 0 is never a valid handle, and a slot's generation changes every time it is freed, so a handle that outlived its capability returns `InvalidHandle` instead of reaching the slot's next occupant. `Lookup(handle, type, rights)` returns `InvalidHandle`, `WrongType` or `MissingRights`, or copies the rights and badge and takes a reference on the object under the table's lock, so a concurrent close cannot free it under the caller. `Capability` also records its table and slot and its place in the derivation tree (#34). A table grows under locks, so the arrays it replaces are only put aside; the next close in that table frees them, with no lock held (#158).

**Initial capabilities.** Every program the kernel starts (`UserProgram`) gets its own process, address space and main thread with every right, listed in `StartInfo` version 2 (`InitialHandleCount`, `InitialHandles`; offsets 200 and 208, checked by `AbiLayoutTests`). Init also gets a copy of the initrd as its fourth (#48), the hardware root as its fifth (#54, [hardware access](#hardware-access)), and in version 4 the GUID of the partition the kernel came from (#77, offset 280). When it ends, they are closed (`Process.CloseAllCapabilities`) and the process released.

**Calls.** `CapInfo(handle)` returns the object's type in bits 0–7 and the rights in bits 8–31; for a memory object, its size in pages in bits 32–63 (#48), so whoever receives one can map it without guessing; the same for an MMIO region, and for an I/O port range its first port in bits 32–47 and its count less one in bits 48–63 (#53). New statuses, appended: `InvalidHandle` 5, `WrongType` 6, `MissingRights` 7, `QuotaExceeded` 8, `PeerDied` 9, `WouldBlock` 10.

**Derivation and revocation** (#34, `CapabilityTree`, pure). Every capability made from another is its child, in whatever table it lands. One global lock guards the tree and is taken before any table's. `Grant` makes a root (an object's first capability, such as the initial ones). `Derive` makes a child with the parent's rights masked by those asked for, and a badge only if the parent has none; memory objects are move-only and refused (`WrongType`). `Move` takes a capability from one table to another, keeping its place (#37). `Close` removes one capability and moves its children up to its parent (or makes them roots), so revoking an ancestor still reaches them. `Revoke` removes every descendant from every table before the lock is released, so none can be used afterwards. It walks post-order along the parent links, without recursion, in time linear in the subtree: a 10,000-deep chain is a host test. `CloseAll` empties a table (`Process.CloseAllCapabilities`). Calls: `CapDuplicate(handle, rights, badge)` (needs `Duplicate`, returns the new handle), `CapClose(handle)`, `CapRevoke(handle)` (needs `Revoke`). Revocation across processes is tested with transfer (#35).

**Tests.** The M7 user-mode tests are one C# program, `tests/UserPrograms/KernelTests` (`kernel-tests` in the initrd), whose argument selects a test; `KernelTestScenarios` runs it and passes only on exit 0. `CapabilityTests` boots `user-caps` on every architecture: the initial handles name their types with every right; 0, a wrong generation, a far generation, an index past the table, the highest index and a random word are `InvalidHandle`. It also boots `user-revoke`: duplicates carry only the rights asked for, duplicating without `Duplicate` and revoking without `Revoke` are refused, revoking the original removes two generations of duplicates and keeps the original, and a closed middle capability's child is still reached by a later revoke. `CapabilityTableTests` (host) covers handle encoding, lookups and their references, stale handles after reuse, growth to the limit and the free list; `CapabilityTreeTests` covers rights, badges, move-only objects, revoke across tables, re-parenting, a 10,000-deep chain, `CloseAll` and `Move`.

## IPC

**Endpoints and messages** (#35, `Core/Ipc`; decided 2026-12-17). `EndpointCreate` (67) makes an endpoint and returns a capability with `Send`, `Receive`, `Duplicate`, `Transfer` and `Revoke`. A message is an info word (bits 0–7 the word count, 0–132; bits 8–10 the capability count, 0–4; bit 11 non-blocking; bits 12–15 must be clear; bits 16–63 a label), 4 words in registers and the rest in the thread's IPC buffer (`src/Abi/IpcBuffer`: `Words[128]`, then `Capabilities[4]`, 1,056 bytes), registered with `IpcBufferSet` (68): 8-byte aligned, and readable and writable at both ends when set; every use goes through the checked copies again. Sending: the argument registers are the endpoint handle, the info and words 0–3. Receiving (`Recv`, `Call`, `ReplyRecv`): seven result registers hold the status, the sender's badge, the info and words 0–3 (x64 `rax, rdx, rdi, rsi, r10, r8, r9`; arm64 `x0`–`x6`; riscv64 `a0`–`a6`; `IHalSyscall.SetReturn`), and the runtime's `dk_syscall6` stores all of them back. Every other register is kept.

**Rendezvous.** An `Endpoint` holds a queue of blocked senders and one of blocked receivers under its lock; each queued thread holds a reference. Senders block until a receiver arrives (no buffering), so a queue grows by at most one entry per blocked thread. Under the lock the kernel hands over the registers and badge, copies the buffer words from the sender's buffer to the receiver's through each one's own page tables, derives each capability into the receiver's table as a child of the sender's (so the sender can revoke it), and wakes whoever was blocked. Before anything is queued, `Prepare` checks the counts, the buffer and that every capability carries `Transfer`; a capability closed afterwards arrives as 0, as does one the receiver's full table cannot take. A slot holding 0 is empty: it passes `Prepare` and arrives as 0 (#124), so a method can leave a capability it returns unset. A receiver with no buffer gets the 4 register words and no capabilities. `Call` leaves the caller waiting; the receiver holds an implicit one-shot reply (`ReplyTo`), which `Reply` and `ReplyRecv` use and clear (`Reply` with none pending: `InvalidArgument`). Threads block through `Scheduler.Block` in a loop on their `IpcWaiting` state, never holding a lock.

**Notifications** (#36). `NotificationCreate` (69) makes a notification: a 64-bit word and a queue of waiters under its lock; the capability has `Signal`, `Wait`, `Duplicate`, `Transfer` and `Revoke`. `NotifySignal(handle, bits)` (25, needs `Signal`) ORs `bits` and the capability's badge into the word, so a badged capability always identifies its signaller (as in seL4); with a waiter queued, the first waiter takes the whole word and wakes. `NotifyWait(handle, flags, timeout)` (26, needs `Wait`) returns the word in the value register and clears it, waiting while it is 0: not at all with flags bit 0 (`WouldBlock`), and at most `timeout` nanoseconds when it is not 0 (#53; then `TimedOut`, as `FutexWait`). Signalling is safe from interrupt context.

**When nobody waits any more** (#184). `NotifySignal` returns `PeerDied` once the last capability with `Wait` is gone, as `Send` does for an endpoint without a receiver. The bits still go in, for a thread that waits already. That is how a service learns that a client or an app has ended: it keeps the notification it was given and signals it with no bits (`Signal(0)`) from time to time. Closing the notification it was made from is not enough by itself for the kernel to say `InvalidHandle`, since a closed capability leaves its children. Before #184 the answer was always Ok, and Network kept the sockets and ports of every app that had ended.

**Non-blocking forms** (#36). Bit 11 of the info word, `MessageInfo.NonBlocking`, makes `Send`, `Call`, `Recv` and `ReplyRecv` return `WouldBlock` instead of waiting when no partner is ready (a `Call`'s wait for its reply still blocks), like seL4's NBSend and NBRecv; bit 0 of `NotifyWait`'s second argument does the same for a notification whose word is 0 (any other flag bit is `InvalidArgument`). Bits 12–15 of the info word are reserved. The syscall fuzzer sets them on exactly those calls, since a single-threaded process waiting on its own endpoint or notification would wait for ever.

**IRQs as notifications** (#36; decided 2026-12-17). An `IrqHandler` names one interrupt line; the kernel creates them: carved from the hardware root or made for an MSI (#54, [hardware access](#hardware-access)), and in M7 test scenarios. `IrqBind(irq, notification, bits)` (60, needs `Bind` and `Signal`) registers the line with `InterruptDispatcher` and binds it, replacing an earlier binding; from then on its interrupt counts and signals the bits. A level-triggered line is also masked (`HalIrq.Disable`), and `IrqAck(irq)` (61, needs `Bind`) unmasks it (`HalIrq.TryEnable`) after the owner has serviced its device, so the device does not interrupt again for the same cause. An edge-triggered line stays enabled, and `IrqAck` does nothing: the I/O APIC drops an edge that arrives while its input is masked (#155). Up to 16 handlers can be bound at once (a fixed table for the interrupt path). The last reference unregisters and disables the line.

**Shared lines** (#65; decided 2026-12-23). PCI devices with wired interrupts share lines, so a level-triggered line can be carved more than once when every holder asks for sharing and for the same polarity. An interrupt signals all of them, since any of their devices may have raised it, and the line is unmasked once each has acknowledged it or its handler has gone. A driver that never acknowledges therefore blocks the others on its line until it is restarted. Edge-triggered lines are never shared.

**Round trips** (`ipc-pingpong`, QEMU TCG, `-smp 4`, 2026-12-17), per `Call`/`ReplyRecv`:

| Architecture | Before #39 | With direct hand-over (#39) | Every call deferred (`ipc-pingpong-deferred`) |
|---|---|---|---|
| x64 | about 69 µs | about 36 µs | about 70 µs |
| arm64 | about 76 µs | about 40 µs | about 68 µs |
| riscv64 | about 119 µs | about 47 µs | about 82 µs |

Before #39, each round trip woke the other thread through the scheduler, usually on another CPU. Now, after the first call, both threads run on one CPU, and every `Call` and `ReplyRecv` switches straight to the other ([Scheduling-context lending](#scheduling-context-lending)).

**Tests.** `IpcTests` runs two `kernel-tests` processes sharing an endpoint the kernel granted as initial handle 3 (`IpcScenarios`), the client's badged. `user-ipc`: a `Call` with all 132 words arrives intact with the badge and its reply comes back with every buffer word changed; a `Send` needs no reply; a duplicate with `Send` and `Transfer` crosses to the server with exactly those rights, and after the client revokes its original the server's handle is `InvalidHandle` (revocation across processes); `Reply` with nothing pending, 5 words without a buffer, 133 words, 5 capabilities and a capability without `Transfer` are refused. `user-notify`: a waiter and a signaller badged 0x100 share a notification; every signal (bits 1, 2, 4, 8) arrives with the badge however signals and waits interleave, and calls without the right, or on handle 0, are refused. `user-irq` (interactive, like M4's serial test): the kernel starts the serial port's receive interrupt and grants an `IrqHandler`; the process binds it to bit 2 of its own notification and prints that it waits, the test types a line, `NotifyWait` returns bit 2 and `IrqAck` succeeds; the kernel then counts the interrupts delivered and drains the UART. `ipc-pingpong` times 100,000 round trips after a 1,000-round-trip warm-up from the endpoint's message count (one per `Call`). Its hand-over counts are read before the first message count and after the last, so their window encloses the messages' (#127). `AbiLayoutTests` (host) checks `IpcBuffer`'s layout and `MessageInfo`'s encoding and limits.

## Scheduling-context lending

**Model** (#39, plan §2 "IPC-aware accounting"; decided 2026-12-17). A server runs a `Call` on its caller's scheduling entity, so the handling is charged to the caller's weight, EEVDF state, real-time budget and process group. A busy client cannot hide its CPU use inside a shared service.
- A thread has its own entity (`KernelThread.OwnEntity`) and the one it runs on now (`Entity`): its own, a borrowed one, or null while it has lent its own.
- The scheduler picks entities and runs their `SchedEntity.Runner`.
- A server that calls on passes the entity on, and each hop records its `Lender`.
- **Return.** The entity goes back when the server replies (`Reply`, or `ReplyRecv`'s reply), when it waits in `Recv` while still holding it (the caller keeps waiting for the reply, holding its entity), or when it exits, which ends the caller's call with `PeerDied` (#40). A killed caller's entity is recalled ([Death handling](#death-handling)).
- **Other waits.** A server that blocks any other way keeps the entity.
- A plain `Send` lends nothing.
- **Affinity** is the thread's (`KernelThread.Affinity`). The entity carries a copy of its runner's mask.
- A thread's `Entity.Cpu` names the CPU it last ran on, which `Wake` locks. An entity given back to a lender, which has always finished switching out, names the CPU it came back on.

**Hand-overs** (`Core/Threading/Scheduler.Lending.cs`), each counted:
- **Direct.** A caller whose receiver has switched out claims it under the receiver's CPU lock (`TryClaim`) and switches straight to it. The entity stays the CPU's running one, so accounting simply goes on. `ReplyRecv` about to wait, with its caller's reply delivered, switches straight back the same way.
- **Placed.** As direct, but the partner's affinity keeps it off this CPU, so it is placed on the entity. A `Reply` that does not wait also places its caller, and the server goes back to its own entity.
- **Deferred.** The receiver hasn't switched out yet. The caller sets `LendTo` and parks its entity as it blocks. The next thread on its CPU publishes it (`LoanReady`) and wakes the receiver, which adopts it before it leaves its IPC wait (`IpcWait.AwaitingLoan`). A server's code never runs a call in its own time.
- **Taken.** `Recv` finds a queued caller. If the caller has switched out, the receiver takes its entity at once. Otherwise it sets the caller's `LendTo` and waits for the publication.

**Which lock guards an entity** (#157). `SchedEntity.Cpu` names the CPU whose lock guards the entity and the thread on it. Code that starts from a thread reads the entity's CPU, takes that lock and looks again. So `Cpu` changes only under the lock of the CPU it names, or while no other CPU can reach the entity. A server that takes an entity from another CPU names its own CPU in it first, a stolen entity is renamed while both locks are held, and placement on another CPU takes the old CPU's lock to rename it. A claimed receiver has no entity until the caller's arrives.

**Tests.**
- `SchedPolicyTests.SwappingTheRunningEntityChargesEachItsOwnTime` (host).
- `IpcTests` on every architecture:
  - `ipc-pingpong` requires 90% of its hand-overs direct, and `ipc-pingpong-deferred` (every call through the deferred path, `Scheduler.ForceDeferredHandOver`) requires every call deferred and every reply right.
  - `user-lend` (`-smp 2`): a client pinned to CPU 0 makes 40 calls that one server on CPU 1 forwards to another, which spins. The client starts 50 ms before the servers, so its first call is taken. The groups' run times are measured from the tenth call on, since a server starts up in its own time, which a loaded host stretches (#139). The client's group must have at least 90% of the three groups' run time (observed 94.0–99.7% on a host overloaded on purpose), and the direct, placed and taken paths must all be used.
  - `user-lend-exit`: a server exits holding its caller's entity, which comes back to the caller, whose call ends with `PeerDied` (#40).

## Death handling

**Model** (#40, plan §2 "Fault isolation and recovery", P3; decided 2026-12-18). Nobody hangs on a dead process. No new syscall or status: `PeerDied` (9) was reserved for it.
- **The reply pair.** A server's `ReplyTo` names the caller its one-shot reply goes to, and that caller's `ReplyFrom` names the server. Both change only under `IpcCalls.ReplyLock`, taken after an endpoint's or a CPU's lock. So a caller waiting for a reply has exactly one thread that can answer it.
- **Holding a woken thread** (#145). Once its wait has ended, a thread can run, exit and be freed before the code that ended the wait reaches it: the reaper's wake is enough. So that code takes a reference first, under the lock that guards the wait, and drops it with `Scheduler.WakeAndRelease`. A receiver holds its caller the same way until `TakeLoan` is done. The reaper drops a last reference, since freeing a thread can end its process, which must not happen after a switch.
- **A server that exits** holding an unanswered call ends it with `PeerDied`: `Scheduler.EndCallOnExit` gives a borrowed entity back and has the next thread on that CPU place the caller (`HandedOver`) or wake it (`Abandoned`).
- **A dropped reply.** A receive that gives a server a new call while it still holds one ends the first with `PeerDied` (`IpcCalls.Pair`). Before, that caller waited for ever.
- **Endpoints with no receiver.** `KernelObject.CapabilityAdded` and `CapabilityRemoved`, called by `CapabilityTree` on grant, derive and release (a move is neither; since #54 it calls `CapabilityMoved`, and `CapabilityRemoved` receives the record), let an endpoint count its capabilities with the Receive right. At 0 it closes: queued senders and receivers end with `PeerDied`, and so does every later `Send`, `Call` and `Recv`. A dead process's table is closed when the reaper reclaims it, which does this for its endpoints; a Receive capability kept elsewhere (a supervisor's, to restart the server) keeps calls queued.
- **Buffers in flight.** A memory object named in a message stays in the sender's table until delivery (#37), so a call that ends with `PeerDied` leaves it with the sender, unmapped and mappable again with its contents. A queued sender that dies has its table closed, which frees the object. A delivered object is the receiver's.
- **Killing a process.** `Process.Kill(record)` (a fault's `ProcessFaults.Kill`, or a test scenario with `ProcessEnd.Killed`) sets the exit record, stops any more of its threads starting, asks every thread on its list (`Process.Adopt` keeps one) to exit, and hands the process to the reaper. Every millisecond until its last thread has gone, the reaper (`Process.EndWaits`):
  - wakes each thread queued on an endpoint or a notification, which takes itself off the queue with the reference it holds on the object (`Endpoint.TryCancel`, `Notification.TryCancel`);
  - ends each wait for a reply (`Scheduler.Abandon`). A caller still holding its entity is completed, and its server's reply dropped (`ReplyAbandoned`: that `Reply` returns `Ok` and delivers nothing). A caller that lent its entity has it **recalled**: under the lock of the CPU the entity is on, the server holding it moves to its own entity there, whether running (the CPU is asked to decide again), queued or blocked; every server between them gets its own back; the entity goes back to the caller, which is placed and exits. Each recall is counted (`Scheduler.Recalls`).
  - A server further up the chain may have its own answer already and wait only for the loan's return to run. The recall takes that away, so it wakes that server (#170). Only the thread that lent the entity to its holder can be in that state.
  - An entity between two threads (parked, published, or handed over and not yet placed) and a caller still on its way to block are left for the next pass. A thread already entering a wait sees its exit request under that wait's lock and does not block. `TakeLoan` re-checks the pair under the caller's CPU lock and lends nothing to a server whose caller a kill has completed meanwhile (`Loan.Abandoned`).
- **Supervisor.** `ProcessCreate`'s notification and `ProcessExitStatus` (#115) report a killed process too, with exit code `0xFFFF_FFFF_FFFF_FFFF`.

**Tests.**
- `CapabilityTreeTests.EveryCapabilityMadeAndRemovedIsReportedWithItsRights` (host).
- `IpcTests` on every architecture (`-smp 2`):
  - `user-peer-died`: a client queues a `Call` carrying a memory object to a server that holds the only Receive capability and faults before it receives. The call ends with `PeerDied`; the client maps the object again and finds its contents; a later `Call` and `Send` fail at once. Then a server receives two calls without replying in between: the first ends with `PeerDied`, and the second is answered with the first's label.
  - `user-kill`, twice: a client's threads wait in `Recv`, in `NotifyWait`, queued in a `Call` carrying a memory object to an endpoint nothing receives on, and inside two calls two servers hold, one blocked in `NotifyWait` and one polling it. The kernel kills the client, which must end with no thread running on; both entities must be recalled and the servers left on their own with no lender; both servers' replies are dropped and their second `Reply` refused; the second round must end with as many free frames as the first. On x64, three runs recalled from blocked, queued and running holders.
  - `user-kill-storm` (#145), with one CPU and with four: 120 clients killed one after another while their threads are queued behind a server that always holds a loan. With one CPU, the kernel without the references panicked in 5 of 9 runs of 60 clients.
  - `user-kill-lend` (#157, `-smp 4`): the same with `Scheduler.BorrowPause`, which stops the server for 0.2 ms halfway through taking each caller's entity. Without the rule above in `Borrow`, all six runs with four CPUs (two on each architecture) hung or panicked.
  - `user-kill-chain` (#170, `-smp 4`): a server passes its clients' calls on to a second one, which `Scheduler.ReplyPause` stops for 0.2 ms between each answer and the loan's return, while the clients are killed. After each kill calls must still go through both servers. Without the wake in `Recall` none did after the first or second kill, on every architecture.
- `ProcessTests.AChildKilledByAFaultIsReportedToItsSupervisor`: in `user-spawn`, a child whose only instruction is undefined is killed, its supervisor's notification fires, and `ProcessExitStatus` gives the killed code.

## API subsystem primitives

**Register state** (#41, plan §2 "Application API layers"; decided 2026-12-18). `ThreadRegisters` (`src/Abi`, 36 words) holds:
- 32 general registers, in each architecture's own numbering (x64 by DWARF number);
- pc, sp and flags;
- the TLS register.

FP/SIMD state is not included.
- **Where it lives.** A trap from user mode records its frame on the thread (`KernelThread.UserFrame`), and `IHalTrap.ReadUserRegisters` and `WriteUserRegisters` read and write it.
- **Checks.** A state is written only if pc and TLS lie in the user half and sp at or below the user limit (`UserRegisters.IsValid`, host-tested). Only the arithmetic flags can change: CF, PF, AF, ZF, SF, DF and OF on x64, and NZCV on arm64.
- **x64.** A written frame that came from a syscall gets another vector, so the return uses `iretq`: `sysretq` would overwrite `rcx` and `r11`.
- **TLS.** On x64 and arm64 the TLS register lives outside the frame. A thread saves it before it stops, and takes a written value on itself as it resumes (`ThreadControl.TakePendingThreadPointer`), since it may not have switched out yet.

**Suspension** (`Core/Threading/ThreadControl.cs`). Every call needs a user thread's capability with Manage.
- **`ThreadSuspend` (43)** raises a count. A running target is interrupted (`Scheduler.Kick`). The call returns once the target:
  - has stopped on its way back to user mode (`ThreadControl.StopIfSuspended`, at every return to user mode and at a first entry);
  - is blocked or sleeping in the kernel;
  - or has not started, or has exited.

  It polls every millisecond, and a stopping thread wakes it sooner. A thread cannot suspend itself: `InvalidArgument`, since nothing could resume it.
- **`ThreadResume` (44)** lowers the count, and wakes the thread at 0. `InvalidArgument` with no count to lower.
- **`ThreadGetState` (45) and `ThreadSetState` (46)** work on a thread that has stopped with a suspension still held, or is held in an exception call; `WouldBlock` otherwise. A thread blocked in the kernel is suspended but not stopped: its frame changes when its call returns. Since #43 `ThreadGetState` also reads a thread suspended while blocked or sleeping in the kernel, for the collector. It gets the registers the thread entered the kernel with; only its result registers can change. `ThreadSetState` still needs a stopped thread.
- **Kill.** A killed process's stopped threads leave, since #40's reaper now wakes every thread it does not abandon.

**Futexes** (`Core/Threading/Futex.cs`). They are keyed by address space and address. No memory is shared (P4), so there are no shared futexes.
- **`FutexWait(address, expected, timeout)` (50):**
  - **Address checks:** `InvalidArgument` if the word is not 4-byte aligned or `expected` exceeds 32 bits; `InvalidAddress` if the word cannot be read.
  - **Mismatch:** `WouldBlock` if the word differs from `expected`. The word is read and the waiter queued under one lock, so no wake is lost.
  - **Waiting:** until `FutexWake`, or `timeout` nanoseconds (0: for ever, capped at 2^62), which gives `TimedOut` (11, a new status). The timed wait is `Scheduler.BlockUntil`, a sleep that a wake ends early.
- **`FutexWake(address, count)` (51)** wakes at most `count` waiters and returns how many it woke. It holds a reference on each until it has woken it.
- **Locking:** one lock and one list for now.

**Exception ports** (`Core/Ipc/ExceptionPorts.cs`):
- **`ExceptionPortBind(target, endpoint)` (55):**
  - **Target:** a thread or a process capability with Manage (`WrongType` for anything else).
  - **Endpoint:** a capability with Send, whose badge goes with every message; 0 unbinds.
  - **Lifetime:** the binding holds the endpoint object. A process's binding goes when it is reclaimed.
- **Delivery.** A fault in user mode goes to the thread's port, or else its process's. With neither, the process is killed as before.
  - The faulting thread makes a kernel-built `Call` (`IpcCalls.CallFromKernel`), lending its entity, with label `0xFFFF_FFFF_FFFF`.
  - The words are the kind (memory fault, invalid instruction, breakpoint, other), the pc, the fault address and the architecture's code.
  - The buffer words are its `ThreadRegisters` (40 words in all), taken from `KernelThread.ExceptionState` rather than its own IPC buffer.
  - While it waits, its state can be read and written as for a suspended thread.
  - A reply to a thread in an exception call brings only register words, never buffer words or capabilities.
- **`ExceptionReply(action, state)` (56)** answers the exception call the caller holds (`InvalidArgument` if none):
  - **Resume (1):** with the checked state, or unchanged if `state` is 0.
  - **Kill (2):** the process is killed.

  A plain `Reply` labelled 1 also resumes. Any other answer, or `PeerDied`, kills the process.
- **Reserved.** `MemClone` (34) and `PagerBind` (35) return `NotImplemented`, and `MemoryObject.Pager` stays the hook.

**Tests.**
- **Host:** `AbiLayoutTests` (the `ThreadRegisters` layout, an exception message's size, status values) and `UserRegistersTests`.
- **`ApiPrimitiveTests`**, on every architecture with 4 CPUs:
  - **`user-exception`** (M7's exit criterion): a process binds a badged port to itself and starts a handler thread, then reads through a null pointer twice. The handler checks the label, the word count, the kind, address 0 and that the registers' pc matches. A reply with a kernel pc is refused. The handler then moves pc to a recovery function on a fresh stack and resumes. The second fault, after a thread port is bound, arrives with the thread port's badge. `MemClone` and `PagerBind` are `NotImplemented`.
  - **`user-suspend`:**
    - A spinning thread is suspended twice and resumed once, and its counter stays still.
    - Its state shows its stack. A kernel pc is refused.
    - It is redirected to a function that signals and exits.
    - A self-suspend, a resume with no suspension, and reading a running thread's state are refused.
    - A thread blocked in `NotifyWait` is suspended at once. Its state can be read while it is blocked (#43), with its stack pointer inside its stack, but writing it gives `WouldBlock` until it is woken and stops. It is then redirected through its fourth argument register (`rcx` on x64), which a `sysretq` return would lose.

    With the `iretq` switch disabled, this scenario hung on x64.
  - **`user-futex`:** a mismatch, a 10 ms timeout, a wake with no waiter, a misaligned and a kernel word, and a waiter woken by `FutexWake` (1 woken, `Ok`).
- **Fuzzer:** the syscall fuzzer counts `TimedOut`, and gives `FutexWait` a timeout of at most 1 ms.

## Memory objects

**Move-only** (#37, plan P4, `Core/Mm/MemoryObject.cs`, `MemoryCalls.cs`). `MemCreate(pages)` (30; 1 to 65,536 pages) allocates zeroed frames owned by `FrameOwner.Process(holder)` and returns a capability with `Read`, `Write`, `Execute`, `Transfer` and `Revoke`, but not `Duplicate`; the derivation tree refuses to derive one anyway (`WrongType`). `MemMap(handle, address, protection)` (31) maps every page into the caller's own space at a page-aligned user address (`AddressSpace.MapFrames`, all or nothing). `protection` is `Read` plus optionally `Write` or `Execute` (never both: `InvalidArgument`) and must be within the capability's rights; an object mapped already is `InvalidArgument`, an overlap or bad address `InvalidAddress`. `MemUnmap(handle)` (32) removes the mapping (`AddressSpace.UnmapFrames`) and drops the space's TLB entries on every CPU (`TlbShootdown.InvalidateAsid`) before it returns. `MemProtect(handle, protection)` (33) unmaps and maps again with the new protection. Mapping into another process's space is left for M8. `MemClone` stays `NotImplemented`. `Pager` is the reserved hook for user-mode pagers (plan §2), always null for now.

**Transfer.** A memory object's capability travels by `CapabilityTree.Move`, never `Derive`. `IpcCalls.Prepare` unmaps a memory object it is about to send, in the sender's context with no lock held, so the invalidation can wait for other CPUs. At delivery the kernel moves the capability and hands every frame to the receiver's process (`PhysicalMemory.Reassign`, which only its current holder can do). An object mapped again in between stays with the sender (its slot in the receiver's buffer is 0), since it cannot be unmapped under the endpoint's lock.

**Lifetime.** The last release unmaps the object and frees its frames, zeroed on free. Because that can wait for other CPUs, `CapabilityTree` now releases removed capabilities' objects only after dropping its lock (`ReleaseRemoved`). Each call releases what it removed itself, before it returns (#176). A process's capabilities are closed before its address space is destroyed (`UserProgram.Discard`), so a mapped object's frames are never freed by the space.

**Tests.** `IpcTests.MemoryObjectsMoveWithTheirContentsAndLeaveTheSender` boots `user-memory` on every architecture, twice, requiring equal free frames after each round: the sender creates 4 pages, is refused `MemCreate(0)`, an oversized count, a duplicate, a misaligned map, a writable-and-executable map and a second map, fills it, makes it read-only and sends it; afterwards its handle is `InvalidHandle` and `DebugPrint` on its old address is `InvalidAddress`. The receiver maps it and finds the pattern, closes it, and maps four fresh 16-page objects that are all zero. `FrameAllocatorTests.ReassignHandsAFrameToAnotherOwnerOnlyFromItsHolder` covers reassignment.

## Processes and threads

**Creation** (#115, `Core/Threading/ProcessCalls.cs`):
- `ProcessCreate(handles, notification, bits, quota)` (40) makes a process with an empty address space and no capabilities, and writes two handles to `handles`: the process (`Manage`, `Duplicate`, `Transfer`, `Revoke`) and its space (`Manage`). The destination is checked before anything is made. A non-zero `notification`, which needs `Signal`, has `bits` signalled on it when the process ends; that is its supervisor.
- `CapGrant(process, handle, rights)` (70) derives one of the caller's capabilities, which needs `Transfer`, into the process's table with at most `rights`. Memory objects are refused (`WrongType`); they go in by `MemMap`.
- `MemMap`'s fourth argument names an address space with `Manage`, or 0 for the caller's own. Mapping a memory object into another process's space hands its frames to that process.
- `ThreadCreate(process, entry, stack, argument, threadPointer)` (41) makes a stopped user thread in the process, 0 meaning the caller's own, and returns a thread capability (`Manage`, `Duplicate`, `Transfer`, `Revoke`). `entry` and `threadPointer` must lie below the user limit and `stack` at or below it (`InvalidAddress`), since the CPU would fault in the kernel entering user mode with anything else. A process that has ended is `PeerDied`.
- `ThreadStart(thread)` (42) starts it once; a second start is `InvalidArgument`.
- `ProcessExitStatus(process)` (71) gives the exit code of the process's main thread (the first it adopted) once the process has ended, whichever thread ends last, and `WouldBlock` before.

**Lifetime.**
- A process counts its started threads. A started thread holds a reference on itself until its stack is freed, and every thread holds one on its process (`Process.Adopt`).
- When the last thread has gone, `FinishSwitch` hands the process to `ProcessReaper`, a kernel thread. The reaper closes the process's capabilities and seals its table (`CapabilityTree.CloseAll` sets the table's limit to 0, so nothing can arrive afterwards), destroys its address space, records how it ended, and signals its supervisor. No thread can start in the process after that.
- A process thread's own reference also goes through the reaper, since releasing it can free the process. A kernel thread's goes in `FinishSwitch`.
- A process that never started a thread is torn down when its last reference goes.
- `UserProgram.Wait` waits for the reaper rather than joining one thread, and then for the reaper to go idle (`WaitIdle`), so the scenarios that count free frames stay exact. Idle includes the killed list and any pass over it still releasing (#122): the reaper holds a killed process until a later pass than its reclaim, and that release can free slab pages.
- An address space keeps a list of the memory objects mapped in it. `Destroy` removes their pages without freeing them: their frames are the objects' to free, even when the object's holder is another process. An object whose space was destroyed counts as unmapped and can be mapped again.

**Tests.** `ProcessTests` boots `user-thread-create` and `user-spawn` on every architecture:
- In `user-thread-create`, the process runs a second thread of its own (C#, on a stack from a memory object, 8 bytes below a 16-byte boundary on x64) that signals a notification. A kernel entry address and a second start are refused.
- In `user-spawn` (and a second child killed by a fault, #40), the process makes an empty child and writes `ThreadExit(42)` for its own architecture (found from `e_machine` in its own ELF header) into a memory object. It is refused a second mapping of that object, then unmaps it and maps it into the child as code. It is also refused `ThreadCreate` and `CapGrant` through a capability without `Manage`. It then starts a thread in the child and waits on the supervisor notification; `ProcessExitStatus` then says 42, and `ThreadCreate` in the ended child is `PeerDied`.
- `CapabilityTreeTests.NothingArrivesInATableAfterCloseAll` covers the sealing.
- The syscall fuzzer calls `ProcessCreate`, `ThreadCreate`, `CapGrant` and `ProcessExitStatus`, but not `ThreadStart`: a started thread would run at a random address in the fuzzer's own process, and its fault would end the run.

## Quotas

**Model** (#38, D18, `Core/Caps/Quota.cs`). A process's quota has four parts:
- memory in bytes and threads, each a limit and an amount used;
- a capability limit, which its table's limit follows;
- the weight of a scheduling group of its own, in which its threads run.

`ProcessCreate`'s fourth argument points to a `ProcessQuota` (memory, threads, capabilities, weight; every part at least 1, else `InvalidArgument`):
- The amounts are carved from the caller's quota. The caller's limits drop by exactly that, and its weight never below 1.
- When there isn't enough, the call is `QuotaExceeded` and nothing changes.
- When a process ends (`Process.Reclaim`, or `Unreferenced` for one that never ran), `Quota.Die` sends its unused memory and threads, its capability limit and its weight up to its nearest live ancestor.
- Each later refund, for an object that outlived it, goes the same way. A quota is reference counted, one reference per charge, so it lives until its last charge is refunded. Its scheduling group is freed with it.
- `QuotaGet(process, info)` (72; 0 for the caller, otherwise `Manage`) writes a `QuotaInfo`: each limit and use, and the weight.

**Charges** (`Core/Caps/Charges.cs`; refunded when the object is freed, through `KernelObject.AttachCharge`):

| What | Charged to | Bytes, threads |
|---|---|---|
| `MemCreate(pages)` | caller | pages × 4096 + pages × 8 + 256 |
| `EndpointCreate`, `NotificationCreate` | caller | 256 |
| `ThreadCreate` | the thread's process | 1,024 + 256 + kernel stack + guard page; 1 thread |
| `ProcessCreate` | caller | 3 × 256 + 4096 (root table) + 1,024 |
| An address space's own pages (`MapZeroed`: the ELF image and stack) | its process | 4096 each |
| Page tables of a user address space | its process | 4096 each, exactly |

Page tables are charged exactly through `Mm/TableCharge`: while an address space holds its lock it names its quota for the current CPU, and `KernelAddressSpace`'s table-frame callbacks charge or refund whatever is named. So `MemMap`, `MemUnmap`, `Destroy` and the ELF loader all pay for exactly the tables they make and free. A mapping that cannot pay for a table fails (`QuotaExceeded` from `MemMap`), with nothing left mapped.

A memory object's charge moves with it. Mapping it into another process's space, or transferring it over IPC (`MemoryObject.TryBeginMove`/`EndMove`), first charges the receiving process. If the receiver cannot pay, `MemMap` is `QuotaExceeded` and a transfer leaves the object with the sender (its slot arrives as 0).

Capability nodes are not charged: the table limit bounds them. IPC needs no queue-slot quota, because the kernel queues no messages; the thread quota bounds the senders a process can have waiting.

**Root quotas** (`Threading/QuotaPolicy.cs`) go to the programs the kernel starts: Init, and the test scenarios' programs. Each gets:
- free memory less a kernel reserve, which is 1/8 of managed memory and at least 16 MiB;
- 1,024 threads;
- 8,192 capabilities (4,096 until #78: with two disks that left room for one app), a number only: tables grow as they are used;
- weight 1024.

The reserve covers the kernel's own structures and the heap overhead that fixed charges miss. `UserProgram.Run`/`Start` take a smaller root quota when a scenario passes one.

**Tests:**
- **`QuotaTests` (host):** carving, refusal by each part, charges at the limit, return on death, and refunds past dead ancestors.
- **`ProcessTests.RunawayAllocationIsRefusedAndTheSystemCarriesOn`** boots `user-quota` on every architecture. `kernel-tests quota` runs twice under a root quota of 16 MiB, 16 threads and 256 capabilities, with free frames equal after each round, and then `kernel-tests caps` runs in a fresh process. The quota test checks:
  - runaway 64-page memory objects stop within one object of the limit;
  - runaway threads stop exactly at the thread limit, and runaway endpoints exactly at the capability limit;
  - a mapping's page tables are charged and its unmap refunds them;
  - a child's quota comes out of the parent's exactly, and the child's `QuotaGet` shows it;
  - a 2 MiB object will not map into a 1 MiB child, and a third thread in a 2-thread child is refused;
  - over-carving and empty or missing quotas are refused;
  - after every step, closing everything brings every part back to where it started.

## riscv64 JIT

ILC compiles IL through a JIT library chosen by target. ILCompiler's package (`runtime.<host RID>.Microsoft.DotNet.ILCompiler`) ships JITs for x64, arm64, arm, x86 and wasm targets, but not for riscv64, which .NET supports only as a community target (plan §17.3). `ilc` accepts `--targetarch:riscv64` and fails without the JIT. `build/lib/clrjit.sh` builds it from `dotnet/runtime` at the tag of the pinned ILCompiler, so that ILC and the JIT speak the same JIT interface version.

**How it is built** (`dk_clrjit_path`, the first time `build.sh --arch riscv64` runs):
1. A shallow, blob-filtered, sparse clone of the tag in `build/clrjit.env`, checking out only `eng`, `src/coreclr` and `src/native` (about 200 MB). The build refuses to continue unless the clone is the commit pinned beside the tag, so a moved tag cannot change what is built.
2. `src/coreclr/build-runtime.sh -<host> -release -ninja false -component alljits` with three CMake arguments:
   - `-DCLR_CMAKE_BUILD_COMMUNITY_ALTJITS=1` adds the community cross-JITs, riscv64 among them. It is what the runtime's own `clr.alljitscommunity` subset passes (`https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/runtime.proj`).
   - `-DCLR_CROSS_COMPONENTS_BUILD=1` leaves out the single-file host, which would otherwise need Kerberos headers. In the JIT's build rules it only stops the host JIT being copied into `sharedFramework`.
   - `-DFEATURE_EVENTSOURCE_XPLAT=0` leaves out the runtime's LTTng tracing, which would otherwise need LTTng headers. The JIT does not use it.
   `-ninja false` builds with make, so Ninja is not needed. With 32 cores the build took 43 s (57 s with the clone).
3. The riscv64 JIT is copied to `.cache/clrjit/<commit>/libclrjit_unix_riscv64_<host>.so`, its SHA-256 is recorded beside it, and the source and build trees are deleted; `build.log` stays. Every later build checks the file against the recorded hash and refuses a mismatch. Delete the directory to rebuild.

`build.sh` stops with an explanation if the host is not Linux (`build-runtime.sh` and the `.so` name are Linux's), if the host CPU is not x64 or arm64, or if the tag in `build/clrjit.env` does not match `IlcVersion`.

**Evidence that the source build matches Microsoft's:** the x64 cross-JIT from the same build (`libclrjit_unix_x64_x64.so`) compiled the kernel to the same 15,450 bytes of `__managedcode` as the JIT in ILCompiler's package, at 11.0.0 and again at 11.0.1 (2026-12-16). The three CMake arguments therefore change nothing in code generation for that target.

**After an ILCompiler version bump:** set `DK_CLRJIT_TAG` to the new version and `DK_CLRJIT_COMMIT` to the commit that tag names (`gh api repos/dotnet/runtime/git/ref/tags/<tag>`), then run `build/test.sh`; the riscv64 JIT rebuilds into a new cache directory.

## Red zone

The System V x86-64 ABI lets a function use the 128 bytes below `%rsp` without moving `%rsp`: the red zone. An interrupt taken in kernel mode pushes its frame at `%rsp` and would overwrite that memory (plan §20). arm64 has no red zone.

**Result:** ILC 11.0.0's x64 code never addresses memory below `%rsp`, and `RedZoneTests` confirmed the same for ILC 11.0.1 on 2026-12-16. All 63 functions in `out/x64/obj/kernel.o` and `out/x64/probe/probe.o` were inspected on 2026-12-16 (1,745 instructions), and no interrupt-stack fallback is needed. The runtime helper probe exercises far more of the code generator than the kernel does, including `stackalloc`.

RyuJIT allocates the whole frame in the prologue, then addresses locals at non-negative offsets from `%rsp`, or at offsets from `%rbp` that stay inside the frame. The prologue shapes seen:

| Prologue | Functions | Example |
|---|---|---|
| none (leaf) | 19 | `RhpReversePInvoke` |
| `push %rax` (aligns the stack for a call) | 6 | `RhpFallbackFailFast` |
| `sub $N,%rsp` | 3 | `__managed__Startup` |
| `push <callee-saved>…` [`sub $N,%rsp` or `push %rax`] | 14 | `probe_large_struct`: `push %r15; push %r14; push %rbx; sub $N,%rsp` |
| `push %rbp; push <callee-saved>…; sub $N,%rsp` or `push %rax`; `lea M(%rsp),%rbp` | 17 | `kmain`: `push %rbp; push %rbx; sub $N,%rsp; lea M(%rsp),%rbp` |
| `push %rbp; mov %rsp,%rbp` | 4 | `EarlyConsole.Initialise` |

The epilogues are `add $N,%rsp` (or `lea M(%rbp),%rsp` after a dynamic allocation), then `pop` of each saved register, then `ret`.

`stackalloc` with a size known only at run time (`probe_stackalloc`) zeroes small buffers with a `push $0` loop. For larger ones it probes each page on the way down and then moves `%rsp` in one step: `test %esp,(%rsp); sub $0x1000,%rsp; cmp %rdi,%rsp; jae …; mov %rdi,%rsp`. Both only lower `%rsp`, and the buffer is then addressed from `%rsp` upwards.

**Guard:** `RedZoneTests` disassembles both objects with `llvm-objdump` and follows `%rsp` and `%rbp` through each function (`tests/Integration/X64/RedZoneChecker.cs`). It fails on any of these:

- a memory operand at a negative offset from `%rsp`;
- a `%rbp`-relative operand below the lowest point the prologue allocated;
- a `%rbp`-relative operand when `%rbp` is not a known frame pointer;
- an indexed `%rsp` or `%rbp` operand, with the stack register as base or as index, whose offset it cannot bound. The one indexed shape it bounds is RyuJIT's prologue loop that zeroes a large frame's locals: `mov $-N,%reg`, then stores at `d(%rbp,%reg)` or `(%reg,%rbp)`, `add $K,%reg`, and `jne` back to the first store, before any branch in the function. The counter rises from `-N` to exactly 0, so each store reaches no lower than `%rbp + d - N`, which is checked like any `%rbp` offset. `EhFrame.TryFind` was the first kernel function with such a loop (2026-12-16);
- any change to `%rsp` it does not recognise. The recognised changes are `push`, `pop`, `add`/`sub $imm`, `sub %reg`, `lea d(%rbp)`, and `mov %reg,%rsp` after a page probe. Anything else fails the test instead of passing silently.

It also checks that a named function (`kmain`, `probe_stackalloc`) was read, so the test cannot pass on empty output. A second test assembles small functions with `clang` that use the red zone in different ways (including a zeroing loop that counts from too far down, an unbounded index, and `%rbp` as the index register), checks that each is reported, and that a correct zeroing loop is not. After an ILC upgrade, a failure names the function and the instruction.

## Why `PublishAot` is not used

Plan §4 first sketched the kernel as an SDK project with `PublishAot=true` and `IlcSystemModule`. That fails. Once `DisableImplicitFrameworkReferences=true` (needed so that nothing references the real BCL), the SDK no longer resolves the ILCompiler pack, and `ImportRuntimeIlcPackageTarget` stops with `The ResolvedILCompilerPack ItemGroup is required`. Calling `ilc` directly is the plan's documented fallback. It also makes every flag explicit (`.learnings/publishaot-cannot-use-custom-corlib.md`).

## Open questions

None.

## Revision history

| Date | Change | Summary |
|---|---|---|
| 2026-12-16 | Created | Pinned versions, the C#-to-IL settings, the ILC flags and why `PublishAot` is not used. |
| 2026-12-16 | Runtime helpers | The native symbols and managed helpers ILC 11 demands per architecture, the interface-dispatch change since ILC 7, and how to refresh the checked-in lists. |
| 2026-12-16 | Boot | Host tools, assembly and link flags, the linker script layout, entry stubs, the Limine pin and how it was verified, the disk image, the QEMU command lines (arm64 on cortex-a72) and source-level debugging. |
| 2026-12-16 | Red zone | ILC 11.0.0's x64 code does not use the red zone: the frame shapes seen and the test that guards the result. |
| 2026-12-16 | Early bring-up | The boot stack and image layout passed to `kmain`, exit status 35 for a stopped boot, and running on other CPU models. |
| 2026-12-16 | Traps | Trap tables and stubs on x64 and arm64, the dispatcher's output, and the test scenarios. |
| 2026-12-16 | Panics | Panic output, symbol lookup, x64 CFI unwinding and the arm64 frame-record walk, the host tests, and the red-zone check's zero-init loop. |
| 2026-12-16 | Versions and pins | SDK 11.0.101 and ILCompiler 11.0.1, the 11.0.1 security release; the refresh procedure found no helper or symbol changes. |
| 2026-12-16 | riscv64 JIT | The riscv64 cross-JIT built from pinned `dotnet/runtime` source, `--arch riscv64` for the runtime helper probe, the riscv64 ILC flags, host tools and native symbols. |
| 2026-12-16 | riscv64 | riscv64 boots: entry, SBI console, semihosting exit, device-tree CPU detection, traps decoded with a page-table walk, frame-record backtraces, the QEMU command line with `acpi=off`, GDB, and every boot, trap and panic test. |
| 2026-12-16 | Physical memory | The frame allocator: bitmap placement, frame 0, the memory map checks, reclaim timing, misuse and the frame-stress scenario. |
| 2026-12-16 | Page tables | The shared page-table walker and its three formats, IHalMmu, the kernel's own tables with a no-execute direct map, the switch, the reclaim of Limine's memory, the command-line copy, and map-stress. |
| 2026-12-16 | Cache modes | PAT, MAIR and Svpbmt encodings, the framebuffer write-combining in the direct map, the device window, and the cache-modes scenario. |
| 2026-12-16 | Kernel heap | The allocation helpers, per-type and size-class slabs, guarded large objects, Kernel.Free, and the heap scenarios. |
| 2026-12-16 | Allocation sites | The DK0001 analyzer in tools/Analyzers, its Roslyn pin, its tests, and test.sh running them. |
| 2026-12-16 | Page ownership | Frame owners, the free-frames-are-zero invariant, W^X refused in Map, and the ownership scenarios. |
| 2026-12-16 | Runtime helpers | The helpers implemented (M3 #17): write barriers, casts, boxing, interface dispatch, GC static bases at start-up, the class-constructor runner, strings, delegates, `throw` as a panic, the stack cookie and its entropy, and the runtime scenarios. |
| 2026-12-16 | Page tables | The kernel image is read-only through the direct map (#112), and the write-code-alias scenario. |
| 2026-12-16 | Kernel language subset | DK0002–DK0005 in tools/Analyzers, the statics rule and StaticConstructorTests (M3 #18). |
| 2026-12-17 | Traps | Traps return: FP/SIMD state saved and restored on every architecture (FXSAVE, then XSAVE, on x64), the breakpoint resume path and the fp-trap scenario (M4 #22). |
| 2026-12-17 | Interrupts and time | ACPI tables through the RSDP request, the portable interrupt and timer contracts, dispatch and tick, x64's APICs, vector map, calibration and clock choice, and the tick and serial-receive scenarios (M4 #19). |
| 2026-12-17 | Interrupts and time | arm64: the device tree kept across reclaim and queried by `compatible`, the GIC (v2 and v3, from ACPI or the device tree), the generic timer and its PPI, PL011 receive, and the arm64 test rows (M4 #20). |
| 2026-12-17 | Interrupts and time | riscv64: the PLIC, the APLIC in direct and MSI mode with the IMSIC, found through `interrupts-extended`; the time CSR with Sstc or the SBI timer; NS16550A receive; and the riscv64 test rows (M4 #21). |
| 2026-12-17 | Atomics and locks | `Interlocked` and `Volatile` in the corlib and what the JIT makes of them, the riscv64 volatile-read and compare-exchange gaps, `LoadAcquire`, interrupt save and restore, the ticket `SpinLock`, DK0006 and the lock tests (M5 #27). |
| 2026-12-17 | Threads and context switch | Kernel stacks with guards, overflow detection on every architecture, `IHalContext` and its switch frames, kernel threads and the one-CPU scheduler with preemption, memory locks, stack lookup for backtraces, the 16 KiB boot stack, and the thread tests (M5 #23). |
| 2026-12-17 | Multiprocessor start-up | Limine MP, per-CPU blocks and pointers, AP start-up, per-CPU interrupt controller, timer, MMU and trap set-up, IPIs, TLB shootdown, the per-CPU scheduler, log lines, panics, the reclaim moved after AP start, and the smp tests (M5 #24). |
| 2026-12-17 | CPU topology | `CpuPlace` and `IHalCpu.DescribeThisCpu`, x64 CPUID decoding through `ICpuVendor`, the PPTT, SRAT and `cpu-map` readers, the core's topology table and report, the PLIC search for multi-node riscv64 machines, and the topology tests (M5 #25). |
| 2026-12-17 | Scheduler | The fair scheduler: EEVDF per CPU, group shares, real-time budgets, idle class, placement, stealing and balancing, affinity, sleep and block, the tickless timer, the policy model and the exit scenarios (M5 #26). |
| 2026-12-17 | Runtime helpers, Interrupts and time, Atomics and locks, riscv64 JIT | References to other projects' source code now point at pinned links instead of copies in `research/sources/`, which no longer holds source code. |
| 2026-12-17 | User mode, Threads and context switch | User address spaces with ASIDs, global kernel mappings, user threads and user-mode entry and traps per architecture, the arm64 console move, affinity changes on running threads, and the user tests (M6 #29). |
| 2026-12-17 | Syscalls, User mode | The syscall ABI in `src/Abi`, syscall entry and exit per architecture (`syscall`/`sysret` with `iretq` fallback, `svc`, `ecall`), the branch-free number clamp, the dispatcher with `DebugPrint`, `ThreadExit` and `Yield`, checked user-memory copies through the page tables, `Join` returning the exit code, and the syscall tests (M6 #28). |
| 2026-12-17 | Syscalls | Syscall numbers are permanent: never changed or reused, new calls numbered after the highest; pinned by a host test. |
| 2026-12-17 | User runtime, initrd and Init, Runtime helpers | The first user runtime and Init in C#, the static-PIE link and the initrd, the Limine module, the strict tar and ELF readers, the loader with RELRO and TLS, `KernelRandom`, `Process`, `RuntimeFailure` for the shared runtime helpers, and the Init tests (M6 #30). |
| 2026-12-17 | User faults, User mode, User runtime, initrd and Init | A fault in user mode kills only its process, with a report, an exit record for its supervisor and reclaim; Init's end is reported and the kernel carries on; x64's #BP gate is DPL 3; the init-crash and user-faults tests (M6 #31). |
| 2026-12-17 | ASLR, syscall fuzzing and speculation, User runtime, initrd and Init | ASLR for every program the kernel starts, `UserProgram`, the syscall fuzzer program and its fixed-seed and opt-in random scenarios, `dk_syscall6`, the speculation report per architecture, and the hardening tests (M6 #32). |
| 2026-12-17 | Assembly and linking | Assembly only where C# cannot do the job, with a per-architecture budget held by `AssemblyBudgetTests`. |
| 2026-12-17 | Capabilities, User runtime, initrd and Init | Kernel objects with reference lifetimes, per-process capability tables with generation-checked handles, initial capabilities in StartInfo v2, CapInfo, the new statuses, and the kernel-tests user program (M7 #33). |
| 2026-12-17 | Capabilities | The derivation tree with grant, derive, move, close (re-parenting) and iterative cascading revoke, and CapDuplicate, CapClose and CapRevoke (M7 #34). |
| 2026-12-17 | IPC, Capabilities, Assembly and linking | Endpoints, Send/Call/Recv/Reply/ReplyRecv with register words, IPC buffers and capability transfer, EndpointCreate and IpcBufferSet, seven result registers, the IPC and ping-pong tests with round-trip times, and the assembly budget raised for the result stores (M7 #35). |
| 2026-12-17 | IPC | Notifications with badges, IRQ handlers bound to notifications with IrqBind and IrqAck, NotificationCreate, and the notify and interrupt tests (M7 #36). |
| 2026-12-17 | Memory objects, Capabilities, IPC | Move-only memory objects with MemCreate, MemMap, MemUnmap and MemProtect, their transfer by move with frame reassignment, the tree releasing objects after its lock, and the memory test (M7 #37). |
| 2026-12-17 | Processes and threads, Memory objects, Capabilities | ProcessCreate, ThreadCreate, ThreadStart, CapGrant and ProcessExitStatus; process lifetime through the process reaper; sealed tables; memory objects mapped into other spaces and detached when a space is destroyed (M7 #115). |
| 2026-12-17 | Quotas, Processes and threads | Hierarchical per-process quotas for memory (with exact page-table charging), threads, capabilities and CPU weight; QuotaGet; ProcessCreate's quota argument (M7 #38). |
| 2026-12-17 | Scheduling-context lending, IPC, Scheduler | Calls run on their caller's scheduling entity, with direct, placed, deferred and taken hand-overs; round trips re-recorded; work after a switch no longer switches itself; the lending tests (M7 #39). |
| 2026-12-18 | API subsystem primitives, Syscalls | Thread register state, counted suspension, futexes with timeouts (`TimedOut`), exception ports with ExceptionPortBind and ExceptionReply, and their tests; the x64 `iretq` return for changed frames (M7 #41). |
| 2026-12-18 | Death handling, Scheduling-context lending, Processes and threads, Scheduler | PeerDied for calls whose server exits, drops their reply or has no Receive capability left; killing a process out of every wait, with a killed caller's entity recalled from its servers; the reaper's wakes no longer switch after a switch; the death tests (M7 #40). |
| 2026-12-18 | User runtime, initrd and Init; Syscalls | The user runtime as a system module: typed syscalls, `Main` through `__managed__Main`, the page heap in the runtime's window, a futex lock, threads with ELF TLS and thread statics, `StartInfo` version 3 with `AddressBits`; the x64 TLS offset fix (#117); the `user-runtime` tests (M8 #42). |
| 2026-12-18 | User runtime, initrd and Init; API subsystem primitives | The user-mode garbage collector and its tests; ThreadGetState reads a thread suspended while blocked in the kernel; FutexWake wakes under its lock (#119) (M8 #43). |
| 2026-12-18 | User runtime, initrd and Init; Syscalls | The BCL subset in the corlib (primitives, strings, StringBuilder, interpolation, collections, comparers, delegates); ProcessExit (73) and process-wide unhandled failures; the per-process string hash; the `user-bcl` tests (M8 #44). |
| 2026-12-18 | User runtime, initrd and Init | Project kinds, the runtime as its own trusted assembly, DotKernel.Corlib.Safe, DK0007, the unsafe inventory and the ECDSA P-384 signing tool; Init built as safe C# and signed (M8 #45). |
| 2026-12-18 | User runtime, initrd and Init | The IPC source generator, the runtime's DotKernel.Ipc library, per-thread IPC buffers, public Status, every output assembly an ILC input, x64 RhpStackProbe; the `user-ipc-generated` tests (M8 #46). |
| 2026-12-18 | Commands; Interface dispatch; SDK, templates and dk | DotKernel.Sdk, DotKernel.Sdk.Testing, the dk-app and dk-library templates, the dk local tool and build/pack.sh; DK_APPS in build.sh; the in-tree sample app and `user-app`; arrays implement IList&lt;T&gt; and the rest through Array&lt;T&gt;, found in the array's own dispatch map (M8 #47). |
| 2026-12-19 | User runtime, initrd and Init | `IpcServer.Serve` closes the capabilities of a call that do not reach the implementation; `IpcReader.CapabilitiesRead` and `CapabilityAt`; the `user-ipc-generated` check (#123). |
| 2026-12-19 | IPC; User runtime, initrd and Init | A 0 capability slot is empty and passes `Prepare`; `IpcServer.Serve` answers a reply the kernel refuses with its status alone, which generated proxies return (#124). |
| 2026-12-19 | Syscalls; User runtime, initrd and Init; Capabilities; Name subsystem and the user-mode loader | `RandomGet` (74); Init's copy of the initrd; `CapInfo` sizes memory objects; the runtime's program loader (`ProgramArchive`, `ProgramOptions`, `ChildProcess`) on the kernel's pure ELF files and `ElfRules.TryForMachine`; public `Rights`, `InitialHandles` and endpoint rights; `DotKernel.Interfaces` with `INameService`; the Name subsystem; `NotFound` and `AlreadyExists`; the IPC protocol table; the `name` tests (M8 #48). |
| 2026-12-19 | IPC | `ipc-pingpong`'s hand-over window encloses its message window, so the deferred count can no longer fall short of the round trips (#127). |
| 2026-12-19 | Name subsystem and the user-mode loader; ApiNative and DotKernel.Api | The subsystem ELF note in every user image and `ElfImage.TryFindNote`; `ProgramOptions.RequiredSubsystem` and `ProgramArchive.CopyArchive`; Name's badge ranges and `NewIdentity`; `IpcServer.ReleaseAfterReply`; the Native API subsystem, `INativeApi` and `DotKernel.Api`; `greeter-app`; Init runs the M8 exit demo; the `NativeApiTests` (M8 #49). |
| 2026-12-19 | Assembly and linking; Syscalls | The assembly reduction: register runs as loops and per-architecture `Macros.S`, one-instruction wrappers as `LEAF`, objects byte-identical; `user-syscalls`' status checks in C#; budgets 654, 644 and 515 (M8 #114). |
| 2026-12-19 | Processes and threads | `ProcessReaper.WaitIdle` also waits for the killed list and an in-progress pass over it, so `user-kill-suspended`'s free-frame count no longer depends on when the reaper drops a killed process (#122). |
| 2026-12-19 | Driver packages | `DotKernel.Drivers` attributes and `DriverManifest`; `dk-manifest`; DK2001–DK2004; `dk-sign --manifest`; driver packages in the initrd as `drivers/<name>/`; `DriverAbi` 1.0; the test driver and its tests (M9 #50). |
| 2026-12-19 | Hardware access; Syscalls; Capabilities; IPC; Assembly and linking | The hardware root and `HardwareCreate` (75); `MmioMap`, `IoPortGrant`, `DmaAlloc`, `DmaSync` and `MsiConfigure`; `HardwareRegistry` and `HardwareRules`; mappings and port grants that last only while their capability stays put (`CapabilityMoved`, `CapabilityRemoved` with the record, `CapabilityTree.Locate`); the x86 I/O permission bitmap, closed everywhere through a shootdown; MSIs on the local APIC, GICv3 ITS, GICv2m and IMSIC; `PlatformAccess.AllocateFrames`; the runtime's `Ports`; budgets 669, 649 and 516; the `hardware` and `user-ioports` tests (M9 #54). |
| 2026-12-21 | Driver SDK; Hardware access; IPC; Capabilities | `DotKernel.Drivers`' `RegisterBlock`, `MmioRegisterBlock`, `PortRegisterBlock`, `Irq`, `DmaBuffer` and `PciConfig` over the runtime's `RegisterWindow`, `PortWindow`, `DmaMemory` and hardware handle types; `DeviceGrant` (10) and `HardwareCreate`'s `Device` kind, taken by `DmaAlloc` and `MsiConfigure`; `NotifyWait`'s timeout; `CapInfo` for MMIO regions and port ranges; 8 and 16-bit `Volatile`; `edu-driver` and the `driver-sdk` tests (M9 #53). An I/O port range of all 65,536 ports keeps its count (#140). |
| 2026-12-21 | Process, Input, Time and Console; Syscalls; ApiNative and DotKernel.Api; Name subsystem and the user-mode loader | The Process subsystem (`IProcessService`) starts every program after Name and itself; Input (`IInput`, keymaps US and UK, repeat, acceleration, subscriber queues), Time (`ITime`, UTC from a source) and Console (`IConsole`, `IConsoleDevice`, sessions); `ServiceRoles`; `ClockGet` (76) and `ProcessKill` (77); the generator's `Capability`; `Clock`, `CurrentProcess`, `ChildProcess.Kill`, `Endpoint.Duplicate`, `Notification.ForSignalling` and `ProgramOptions.Grant(Capability)`; ApiNative starts apps through Process and loses `UsePrograms`; the `subsystems` tests (M9 #56). |
| 2026-12-21 | Driver signatures in user mode; Device subsystem; Driver SDK | `DotKernel.Crypto` (SHA-256, SHA-384, ECDSA P-384 verification, driver records); the Device subsystem (`IDeviceManager`, `IDriverControl`): the signed index, binding, sessions, crash restart, `Load`, `Unload`, `Reload`; `IDriver`, `DeviceContext` and `DriverHost`; `Platform.Architecture`, `Capability.Duplicate` and `Revoke`, `ProgramArchive.Names` and `Read`, `TarArchive.TryNext`; `edu-driver` as an `IDriver`; the refusal fixtures and the `devices` tests (M9 #51). |
| 2026-12-21 | Bus drivers; Device subsystem; Hardware access; Driver SDK | `HardwareCreate`'s `Firmware` kind and `FirmwareCopies`; Device holds the root again: `StartPlatform`, `ReportChild`, `DescribeResource`, `CommitChild`, `ReleaseResource`, descriptions with each resource; `[MatchBus]` and `bus:` keys; `ChildBuilder`, `DeviceContext.Firmware`, `TryDescribe` and `Release`; `MemoryObject.ReadAll` and `HardwareRoot`; `acpi-platform`, `dt-platform` and `pci`; the `buses` tests (M9 #52). |
| 2026-12-21 | Device drivers; Device subsystem; Hardware access; Bus drivers; Driver SDK | The first device drivers (#55): `uart16550`, `pl011`, `cmos-rtc`, `pl031-rtc`, `goldfish-rtc`, `boot-clock`, `boot-framebuffer` (`IDisplayDevice`) and `ps2`; manifests' `feeds` and `UseServices`; the Limine framebuffer and date-at-boot requests and firmware copies 3 and 4; the firmware console UART reserved; driver quotas; the `drivers` scenario with a QMP harness. |
| 2026-12-21 | Device subsystem; Syscalls; Driver SDK; Hardware access | Hot-plug (#57): `RemoveNode(node, surprise)` and `DeviceContext.RemoveChild`; `RemoveDevice(device, surprise)`; `EndpointShut` (78) and `Status.DeviceRemoved` (14); the SDK shuts a removed device's endpoints and wakes its interrupt waits; DMA memory and MSIs made through a grant are its children (`CapabilityTree.GrantUnder`); lowest-free device names; idle instances stop after 30 s; the fuzzer calls `EndpointShut`. |
| 2026-12-21 | Device drivers; Process, Input, Time and Console | #142: `ITime.SeedUtc` (a weak source, ignored once a clock has set UTC) and `ITime.Source`; boot-clock seeds rather than sets, since edk2 on riscv64 reports a fixed date. |
| 2026-12-21 | Supervision; Process, Input, Time and Console; Device subsystem; ApiNative and DotKernel.Api | The supervision tree (#58): `RestartPolicy` shared by Init, Device and ApiNative; Init's `Supervised` watchers, restarts on the same endpoint, `Revive`, `Refeed`, `EndAllOf`, `Manifest`; Console subscribes again and Input numbers subscriptions from its start; core loss (`InitExit.CoreLoss`) and `KernelStop.Restart` with `IHalPlatform.Reset` (FADT reset register or i8042, PSCI `SYSTEM_RESET`, SBI System Reset); app manifests with `restart`; arm64 assembly budget 653. |
| 2026-12-21 | Least privilege; ApiNative and DotKernel.Api; Process, Input, Time and Console | Least privilege by manifest (#59): app manifests with `services`, `memory_mib`, `threads`, `capabilities`; `AppPolicy`; app signatures covering the manifest, verified by Process (`AppSignatures`); `INativeApi.UseServices`; fixed service slots with `GrantEmpty`; `NativeApi.Time`, `Console` and `Input`; `InitialHandles.Describe` and the subsystems' grant list. |
| 2026-12-21 | Log and Config; Trusted prompt; Syscalls; Least privilege; Supervision | The Log and Config subsystems and the text-mode trusted prompt (#60): supervisor-minted writers and sections (`LogBadges`), the hash-chained audit stream, crash reports from `ProcessExitRecord` (80), the kernel log ring and `KernelLogRead` (79), typed settings from manifests (`[Setting]`, `DotKernelSettings`), `IConsole.Prompt`; Process's pool 320 MiB. |
| 2026-12-22 | Syscalls | Processes are named (#125): `ProcessSetName` (81); the loader names every program, and its lines read `user <name>: …`; programs dropped their own prefixes. |
| 2026-12-22 | SDK, templates and dk | `DotKernel.Sdk` carries `DotKernel.Interfaces` and `DotKernel.Api`; `HostApi` in `DotKernel.Sdk.Testing`; the `dk-app` template registers a service (#126). |
| 2026-12-22 | Death handling | Whoever ends a thread's wait holds a reference on it until it has been woken; `user-kill-storm` (#145). |
| 2026-12-22 | Virtio; Debug subsystem; Driver SDK; SDK, templates and dk; Syscalls; Least privilege; Process, Input, Time and Console | Driver tooling (#61): `VirtioPciDevice` and `Virtqueue`, `virtio-console` and `IByteStream`; the Debug subsystem and developer mode; `ProcessThread` (82) and `ProcessRead` (83); host hardware doubles and a simulated virtio-blk; the `dk-driver` and `dk-subsystem` templates; Process's threads 512. |
| 2026-12-22 | Driver SDK | Register reads keep their width: `RegisterWindow`'s are never inlined (#148). |
| 2026-12-22 | Shell; Supervision; Syscalls; Least privilege; Trusted prompt; Process, Input, Time and Console; Device subsystem | The shell and an Init that stays up (#149): `SerialRead` (84), `SerialWrite` (85) and the `SerialConsole` object; `IDeviceManager.NodeAt` and `Kill`; ordinary Console writes lose control characters; the first Enter settles the trusted prompt. |
| 2026-12-22 | Device subsystem | Two devices on one driver instance and two clients on one device, shown with virtio consoles: the `sharing` scenario (#150). |
| 2026-12-22 | User mode | Written code is made visible to instruction fetch on every CPU before it is mapped executable (#116). |
| 2026-12-22 | Scheduling-context lending | `user-lend` measures from the tenth call on, leaving the servers' start-up out (#139). |
| 2026-12-22 | Device subsystem | Device closes the capabilities it makes to send, so a dead driver's control endpoint closes (#141). |
| 2026-12-22 | Device subsystem | A reload offers a driver the devices it refused before (#153). |
| 2026-12-22 | Supervision | Init and ApiNative close the capabilities they make to start programs (#152); `CurrentProcess.CapabilitiesHeld`. |
| 2026-12-22 | ACPI subsystem | The AML interpreter, its limits, and the `acpi` subsystem Init starts where there are ACPI tables (#62). |
| 2026-12-22 | IPC | Only level-triggered lines are masked until `IrqAck`, so x64 no longer loses edges (#155). |
| 2026-12-22 | Hardware access; ACPI subsystem; Syscalls | Firmware regions: the kernel checks and does each access of the firmware's code (`FirmwareRegionAccess`), PCI addressing, `_REG`; the assembly budgets are 681 x64, 659 arm64 and 523 riscv64 (#63). |
| 2026-12-22 | ACPI subsystem | ACPICA's test suite as an opt-in conformance test, and what it corrected: references, result types, region placement, register limits, sync levels (#62). |
| 2026-12-22 | ACPI subsystem | The Embedded Controller: protocol, discovery, regions and polled query events (#64). |
| 2026-12-23 | Device subsystem | Resources are carved when a driver is bound, so a reloaded or restarted pci finds its functions again (#156). |
| 2026-12-23 | ACPI subsystem; Bus drivers; Device subsystem; IPC; Hardware access | Devices from the namespace, reported by the ACPI subsystem in place of acpi-platform; `_PRT` routes, shared level-triggered lines and wired interrupts for PCI; `_OSC` (#65). |
| 2026-12-23 | Scheduling-context lending, Death handling | An entity changes its CPU only under the lock of the CPU it names; `user-kill-lend` (#157). |
| 2026-12-24 | ACPI subsystem; Bus drivers; Device subsystem; Driver SDK; Syscalls | The platform's events: the ACPI interrupt, fixed buttons, general-purpose events, the global lock, `Notify`, docks, and PCI hot-plug through the firmware (`FirmwareEvent`, 87) (#66). |
| 2026-12-24 | ACPI subsystem; Device drivers; Device subsystem; Driver SDK; Shell | Button, battery, AC adapter and thermal drivers; the handle through which a driver asks the firmware about its own device; the shell's `power` (#67). |
| 2026-12-24 | ACPI subsystem | Sleep states and the methods around them, for the Power subsystem; a search for `\_S5` that runs no firmware code (#68). |
| 2026-12-24 | ACPI subsystem; Device drivers | arm64's events: the Generic Event Device's interrupts through the driver `acpi-events` (#69). |
| 2026-12-24 | Log and Config | A name keeps its writer's number, so starting apps no longer uses Log's room up (#154). |
| 2026-12-24 | Device drivers | Disks: `IBlockDevice`, the drivers `virtio-blk`, `nvme` and `ahci`, the `Storage` role, and bus mastering turned off before a device's resources are taken back (#70). |
| 2026-12-24 | Kernel heap; Capabilities | A capability table that grows no longer frees its old arrays under a lock, which could hang every CPU (#158). |
| 2026-12-24 | Storage subsystem; Device subsystem | Partitions, the write-back cache with barriers, `IStorage`, and how Storage follows the disks (#71). |
| 2026-12-24 | Bus drivers; Device subsystem; Storage subsystem | Native PCIe hot-plug, and one path for orderly removal that has Storage let go of its disks first (#72). |
| 2026-12-24 | Device drivers; Bus drivers; Shell | AHCI disks and NVMe namespaces come and go; an ejection takes the nearest thing that comes out; the `hot-plug` scenario (#72). |
| 2026-12-25 | User runtime, initrd and Init | A thread, a page buffer and a first IPC call collect garbage before they are refused memory (#160). |
| 2026-12-25 | FileSystem subsystem; Device subsystem; Storage subsystem; Process | Volumes mounted through drivers that Device runs, and files reached by capability; Process's memory follows the machine's (#75). |
| 2026-12-26 | Filesystem drivers; Storage subsystem; Device subsystem; FileSystem subsystem | FAT32 volumes read and written, the initrd as a volume, and a driver process for each volume (#76). |
| 2026-12-26 | FileSystem subsystem; User runtime, initrd and Init; build scripts | The volume the system was started from is mounted at `/`, with its four directories; `StartInfo` version 4; `run.sh --image` (#77). |
| 2026-12-26 | Device subsystem; FileSystem subsystem | A volume that outlives Device is reported to the new one, whose nodes have numbers of their own (#161). |
| 2026-12-26 | Multiprocessor start-up | A TLB shootdown request is taken and served with interrupts masked, and a stress test for it (#162). |
| 2026-12-26 | Least privilege | An app is known to ApiNative, with its Log writer and Config section, before it runs (#163). |
| 2026-12-26 | Storage subsystem | No volume is opened on a disk that Device does not publish (#164). |
| 2026-12-26 | FileSystem subsystem; Least privilege | Each app has its own directory `/Data/<app>`, and no other files (#74). |
| 2026-12-26 | FileSystem subsystem | FileSystem logs each step of its end (#165). |
| 2026-12-26 | Driver signatures in user mode; SDK, templates and dk | SHA-512, hashing in parts, HMAC and comparison in constant time; `DotKernel.Crypto` in the SDK (#108). |
| 2026-12-26 | Log and Config; FileSystem subsystem; Least privilege | Settings, events, crash reports and the audit chain are on the system volume and there after a reboot (#78). |
| 2026-12-27 | Scheduling-context lending, Death handling | A recall wakes a server of the chain that has its answer and waited only for the loan's return (#170). |
| 2026-12-27 | Device drivers | Bus mastering is off until a device is reset, and turned off by Device when a bus reports it (#169). |
| 2026-12-27 | Supervision; Process, Input, Time and Console | The programs of a supervisor that died give back their places in Process (#168). |
| 2026-12-27 | Packages; Shell; Least privilege; Process, Input, Time and Console; Quotas; the build scripts and `dk` | The Package subsystem and the `.dkpkg` format; installed apps; the shell's `pkg` and `run`; `dk deploy` and the Deploy subsystem; up to nine grants at a start; the root quota has 8,192 capabilities (#78). |
| 2026-12-27 | Storage subsystem | `volume-tests` has a badge of its own, so that it does not lose its watch to FileSystem (#171). |
| 2026-12-26 | IOMMU; Device drivers | A device behind a RISC-V IOMMU reaches only its driver's DMA memory; `run.sh --iommu` (#73). |
| 2026-12-26 | IOMMU | The same behind Intel's VT-d; memory that the firmware reserved for a device stays open to it (#73). |
| 2026-12-26 | IOMMU | The same behind Arm's SMMUv3 (#73). |
| 2026-12-26 | Assembly and linking; IOMMU | The x64 assembly budget is 682, for `clflush`; a limit of the SMMUv3 driver (#73). |
| 2026-12-27 | Turning the machine off; Syscalls; ACPI subsystem; Shell; Least privilege; Supervision | Shutdown and restart in order, by the shell, the power button and a critical temperature: the Power subsystem, `MachineStop`, apps that are told, and an end for what hangs (#79). |
| 2026-12-27 | Multiprocessor start-up | A program's longest log line goes out whole; a thread costs its quota 512 bytes more (#172). |
| 2026-12-27 | Log and Config | Audit records that wait take one flush together, and Init waits 30 s for the last of them (#173). |
| 2026-12-27 | Drivers on the disk; Packages; Shell; Least privilege | Device loads the drivers that a boot does not need from `/System/Drivers`; `drv install`; packages of drivers (#80). |
| 2026-12-27 | FileSystem subsystem; Bus drivers | Before a disk is taken out, FileSystem writes its volumes out and unmounts them (#72). |
| 2026-12-27 | Shell; Least privilege | File commands, with a role that cannot change `/System` and `/Apps` (#174). |
| 2026-12-27 | Bus drivers | A card that was pulled out unannounced is noticed under the firmware's hot-plug too, when its slot is looked at (#159). |
| 2026-12-27 | Bus drivers | The `xhci` driver: USB host controllers, their ports, and the devices on them (#81). |
| 2026-12-28 | Memory objects | Closing and revoking return only once what they removed is released (#176). |
| 2026-12-28 | Bus drivers | The USB bus: transfers for class drivers through `xhci`, an interface for each of them, and the `usb-hub` driver (#82). Disk images are 128 MiB. |
| 2026-12-28 | Bus drivers | A USB device that refuses to clear a halt works on under a new driver (#177). |
| 2026-12-28 | Bus drivers | The `usb-hid` driver: USB keyboards and mice (#83). |
| 2026-12-28 | Bus drivers | The `usb-storage` driver: USB sticks, disks and card readers (#84). |
| 2026-12-28 | Bus drivers | `INetDevice`: the interface of network cards, its batches of frames, and a driver's side of it (#86). |
| 2026-12-28 | Bus drivers | The `virtio-net` driver, and what the drivers of network cards share (#87). |
| 2026-12-28 | Bus drivers | The `e1000e` driver for Intel 82574 cards (#87). |
| 2026-12-28 | Bus drivers | The `usb-net` driver for USB network adapters, and what the USB bus does for them: the choice of a configuration, and interfaces that belong together (#87). |
| 2026-12-28 | Network subsystem; User runtime, initrd and Init | The core of the TCP/IP stack: interfaces, ARP, IPv4, ICMP and loopback; `Math.Min` (#88). |
| 2026-12-28 | Network subsystem; Least privilege; Process, Input, Time and Console | The Network subsystem runs: `INetwork`, UDP sockets and DHCP (#88). |
| 2026-12-28 | Network subsystem; Least privilege | IPv6, neighbour discovery, and the addresses an interface gives itself; Network has a Config section (#88). |
| 2026-12-29 | Device drivers; Bus drivers | Drivers of buses and of network cards have 16 MiB, and a network card whose driver was short of memory goes on (#181). |
| 2026-12-29 | Network subsystem | TCP: connections and listeners, for programs with the `Network` role (#88). |
| 2026-12-29 | Runtime helpers | Copies and fills go in words (#88). |
| 2026-12-29 | Bus drivers | `e1000e` fills in the checksums of short frames itself (#182). |
| 2026-12-29 | Network subsystem | The offloads of cards, and the measured throughput (#88). |
| 2026-12-29 | Shell; Network subsystem; Least privilege | `net` and `ping` (#88). |
| 2026-12-29 | Network subsystem; Shell | The search for names, and the servers that networks name (#89). |
| 2026-12-29 | Process, Input, Time and Console; Least privilege | Time from time servers (#89). |
| 2026-12-29 | Network subsystem; Least privilege | Sockets for apps, and keep-alive (#90). |
| 2026-12-29 | Network subsystem; Least privilege; Shell | Permissions of apps for the network, and the owner's say in them (#91). |
| 2026-12-29 | Cryptography for TLS; Driver signatures in user mode | Encryption, key agreement and more signatures (#93). |
| 2026-12-29 | TLS; Trusted authorities; Shell | The TLS 1.3 client, whose certificates are believed, `fetch` and `trust` (#93). |
| 2026-12-29 | Repositories; Shell; Packages | Package repositories over HTTPS and `pkg update` (#92). |
| 2026-12-29 | Display; Device drivers; Process, Input, Time and Console | The Display subsystem: compositor, the console on the screen, and the keyboard and mouse through it (#94). |
| 2026-12-29 | IPC | A signal says when nobody can wait for it any more (#184). |
| 2026-12-29 | Shell | `exit` ends the shell though an app that it started still runs (#185). |
| 2026-12-29 | Display; ApiNative and DotKernel.Api; Least privilege | Windows for apps: `IAppDisplay`, `DotKernel.Api.Window` and the service `windows`; the service `input` is gone (#95). |
| 2026-12-29 | Gui toolkit; ApiNative and DotKernel.Api; Driver SDK | `DotKernel.Gui`: drawing, TrueType and PSF fonts, widgets, layouts and themes; the DejaVu fonts, which apps get from ApiNative (#96). |
