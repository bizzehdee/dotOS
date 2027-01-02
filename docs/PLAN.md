# dotOS: plan for an operating system with a microkernel architecture, in C# (.NET 11 NativeAOT)

dotOS is a complete operating system, not just a kernel. It has a boot path, a small capability-based microkernel, system subsystems (processes, devices, storage, filesystems, input, display, time), loadable drivers, API subsystems that define what applications program against, a GUI, and applications. The **microkernel is the architecture, not the product**: it is the one privileged component, and everything else is built on top of it as ordinary user-mode processes.

Targets: **x86_64 (AMD and Intel), arm64 (AArch64) and riscv64**, all through a hardware abstraction layer (HAL).

**Layers of the OS, top to bottom:**

| Layer | What it is | Built in |
|-------|------------|----------|
| Applications | Shell, Terminal, File Manager, Text Editor, Settings | M14 |
| API subsystems | The programming model apps see: Native now; POSIX and .NET CoreCLR later | M8 (Native), M16 (others) |
| GUI | Display subsystem (compositor) + C# widget toolkit + desktop shell | M14 |
| System subsystems | Init, Name, Process, Device, ACPI, Storage, FileSystem, Network, Input, Display, Time, Power, Config, Log, Package, Console | M8–M14 |
| Drivers | Loadable from disk: bus, storage, filesystem, input, display, misc | M9–M14 |
| User runtime | Minimal corlib, GC, IPC SDK, driver SDK | M8 |
| Microkernel | Memory, threads, scheduling, IPC, capabilities, IRQ routing | M1–M7 |
| HAL | x86_64, arm64, riscv64 implementations | M1–M7 |
| Boot | Limine on UEFI | M0 |

**Core principles.** These outrank features and performance. When a design choice conflicts with one of them, the principle wins.

| # | Principle | In practice |
|---|-----------|-------------|
| P1 | **Security first** | Least privilege through capabilities, no ambient authority, a verified boot chain, W^X, ASLR, signed drivers, IOMMU-confined DMA. See §2, "Security model". |
| P2 | **Memory safety** | Apps, drivers and subsystems are safe C#; the build rejects `unsafe` there. `unsafe` exists only in a small, audited trusted core (kernel, HAL, user runtime/GC, SDK wrappers). Hardware isolation contains anything that slips through. See §2, "Memory safety". |
| P3 | **Fault isolation** | A crash of any single app, driver or subsystem never brings the system down. It is contained to its process, cleaned up, reported to its supervisor and, where it makes sense, restarted. Only a kernel bug can stop the system. See §2, "Fault isolation and recovery". |
| P4 | **One owner per physical page** | No physical page is ever mapped into two processes at the same time. Data moves between processes by kernel copy or by transferring page ownership; nothing is shared. Pages are zeroed before they're reused. See §2, "Physical memory ownership". |

## 1. Goals and non-goals

**Goals**
- A complete **operating system** written in C# and compiled ahead of time with the .NET 11 NativeAOT compiler (ILC): kernel, system services, drivers, GUI and apps.
- **Secure, memory-safe and crash-resilient by design**, following the core principles P1–P4 above.
- **Many applications at once, on every core:** a fair, preemptive scheduler that shares CPU time fairly between applications (not just threads) and uses all cores and hardware threads, aware of SMT, hybrid (performance/efficiency) cores and NUMA (§2, "Process and thread scheduling").
- **Networking:** wired Ethernet, IPv4 and IPv6, TCP/UDP, DHCP, DNS, sockets for apps with per-app network permissions, and a TLS 1.3 client library (§12).
- **Power management:** orderly shutdown and reboot, the power button, tickless and deep CPU idle, CPU frequency scaling and device runtime power saving, within what's possible without ACPI AML (§13).
- **Hot-plug wherever the hardware supports it**: USB, PCIe native hot-plug (including NVMe bays), SATA/eSATA ports, NVMe namespaces and virtio devices are added and removed at runtime, with orderly and surprise removal; CPUs can go online/offline, and memory hot-add follows later (§8.2).
- A **microkernel architecture**: a small capability-based kernel does only what must be privileged (address spaces, threads and scheduling, IPC, capabilities, interrupt routing, handing out hardware resources). Every other part of the OS is a user-mode process.
- **Three architectures from one code base:** x86_64, arm64 and riscv64. Everything architecture-specific lives behind a **HAL** inside the kernel; the kernel core, all subsystems, all drivers and all apps are architecture-neutral C# compiled once per architecture.
- **Every OS service is a subsystem or a driver**, running in its own isolated user-mode domain. **Drivers are loaded from disk at runtime, once for the whole system**, shared by all clients over IPC, and can be unloaded, reloaded and restarted after a crash without taking the system down.
- **Application APIs are subsystems too.** Apps never call the kernel directly; they run under an **API subsystem** (the native dotOS API first). POSIX and .NET CoreCLR compatibility can then be added later as further API subsystems without changing the kernel or the system services (§2, "Application API layers").
- **Keyboard and mouse over both PS/2 (x86) and USB** (xHCI + HID, on every architecture), merged into one input event stream.
- A **GUI layer**: a user-mode compositor/window server, a C# widget toolkit, and a mouse cursor, running on the UEFI framebuffer.
- **FAT32 with full read and write**: create, delete, rename, truncate and extend files and directories, long file names (VFAT LFN), timestamps, and a crash-tolerant write-back cache.
- **UEFI is a hard requirement on every architecture.** No legacy BIOS, no CSM (Compatibility Support Module), no MBR boot code. A machine without UEFI firmware, or with only legacy boot enabled, is not supported (§2, "Firmware requirements").
- Boots on QEMU for all three architectures first, then on real UEFI machines: AMD and Intel PCs, at least one arm64 machine and at least one riscv64 board.
- The parts that have no hardware dependency can be tested on a normal .NET host.

**Non-goals (for now)**
- GPU acceleration. The GUI is software-rendered into the linear framebuffer; virtio-gpu is optional later.
- Wi-Fi, Bluetooth and audio in the first versions (stretch goals).
- Running the stock .NET BCL or GC in the kernel.
- Legacy BIOS boot, CSM, or booting from MBR partition tables. These are permanently out of scope, not deferred.
- 32-bit architectures (x86, arm32, rv32) and big-endian systems.
- Drivers or programs in languages other than C#. Everything dotOS ships is built with the dotOS SDK (future API subsystems may host foreign binaries).
- Multiple user accounts and login: dotOS is single-user (§14.1).
- Implementing the POSIX or CoreCLR API subsystems now. Only the native API subsystem is built; the architecture and kernel primitives are designed so the others can be added later (M16).

## 2. Key architecture decisions

| # | Decision | Choice | Why |
|---|----------|--------|-----|
| D1 | Boot path | **UEFI only**: Limine as a UEFI application (BIOS support not built or installed), same boot protocol on all three architectures | UEFI is a requirement; CSM and legacy BIOS are not supported. Limine boots ELF kernels on x86_64, arm64 and riscv64 and hands over the memory map, a higher-half direct map, the framebuffer, ACPI RSDP or device tree, the initrd as a module, and started secondary CPUs. One boot protocol means one boot path in the kernel. |
| D2 | Object format and ABI | **ELF everywhere**: ILC targets `linux-x64`, `linux-arm64`, `linux-riscv64` and we link with `ld.lld` and our own linker scripts | `linux-riscv64` is the only ILC target that exists for RISC-V, so ELF is the common denominator. It also gives DWARF debug info, so GDB works against QEMU on every architecture. |
| D3 | Runtime | **Our own minimal system module** (`DotOS.Corlib`), with no BCL | NativeAOT can compile against a custom system module (`IlcSystemModule` / `--systemmodule`). We supply `System.Object`, `String`, `Span<T>` and the runtime helpers ILC calls (`RhpNewFast`, `RhpAssignRef`, `memset`/`memcpy`, …). |
| D4 | Kernel memory | **No GC in the kernel.** Typed slab/pool allocators with explicit lifetimes, tied to capability ref-counts. | A kernel GC adds pause times and huge complexity. Kernel objects have clear owners (capabilities), so explicit lifetimes are a natural fit. |
| D5 | Isolation | **Hardware**: user mode (ring 3 / EL0 / U-mode) with a page table per process | The standard model for a microkernel-based OS; it doesn't depend on C# safety guarantees, which NativeAOT `unsafe` code can bypass. Singularity-style software isolation was considered and rejected (§21). |
| D6 | IPC | **seL4/Zircon-inspired**: synchronous endpoints (Call/ReplyRecv), async notifications; bulk data by **page-ownership transfer**, never shared memory | Synchronous IPC keeps the kernel small and fast. Notifications cover IRQs and doorbells. Transfer keeps zero-copy without violating P4. |
| D7 | Drivers | **User-mode driver domains, loaded from disk at runtime, one instance per driver for the whole system, reached by everyone over IPC**, given capabilities for MMIO, I/O ports (x86 only), IRQs and DMA memory | The point of a microkernel architecture: a driver is a shared system service, never duplicated per application, and isolated so its crash can't take down the kernel. Drivers are architecture-neutral C# against a driver SDK, shipped as one ELF per architecture. |
| D8 | HAL | **Compile-time HAL**: C# interfaces with `static abstract` members define the contract; each architecture provides static implementations; the build selects one per kernel image | Zero-cost (calls are static and inlinable, no virtual dispatch), and the C# compiler checks that every architecture implements the whole contract. See §3. |
| D9 | Assembly | A small set of **`.S` files per architecture**, assembled by `clang` (one LLVM toolchain for all three) | C# can't emit privileged instructions (`lgdt`/`iretq`, `msr`/`eret`, `csrw`/`sret`, …). Keep the assembly tiny: trap entry, context switch, syscall entry, and register/CSR accessors. |
| D10 | Memory layout | **Higher-half kernel in the top 2 GiB on all three**, at a random address (#105); Limine's direct map of physical RAM; user space in the lower half | Fits x86_64 4-level paging, arm64 TTBR1 (48-bit VA) and RISC-V Sv39/Sv48, so the core uses one layout. |
| D11 | Platform discovery | **ACPI or device tree**, both supported. The kernel parses only what it needs (interrupt controller, timer, CPUs); **user-mode Platform drivers** (`AcpiPlatform`, `DtPlatform`) report everything else | x86 PCs use ACPI; arm64 servers use ACPI; arm64 boards and riscv64 use device trees. |
| D12 | CPU vendors (x86) | Only architectural features common to AMD and Intel, behind an `ICpuVendor` interface in the x64 HAL | See §17.1. |
| D13 | Input | Both buses feed a user-mode **Input subsystem**, which emits one event stream | PS/2 and USB HID are separate drivers. The GUI and console never talk to a bus driver. |
| D14 | GUI | A **user-mode compositor** (the Display subsystem) with **swap-chain window surfaces passed by ownership transfer**, plus a C# toolkit library | The kernel knows nothing about graphics. An app and the compositor never have the same buffer mapped at once (P4). |
| D15 | Storage | Block devices (virtio-blk, NVMe, AHCI, USB mass storage) → partitions (GPT/MBR) → **Fat32 filesystem driver** behind the FileSystem subsystem (VFS) | FAT32 is also the format of the EFI System Partition, so the OS can read and write its own boot volume. |
| D16 | Physical memory | **One owner per page** (P4): `MemoryObject` capabilities are move-only, a memory object is mapped in at most one address space, and pages are zeroed before changing owner or being freed | Removes a whole class of attacks (shared-memory races, time-of-check/time-of-use, data leaks between processes). |
| D17 | Unsafe code | **Trusted core only** (P2): kernel, HAL, user runtime/GC and the SDK's audited wrappers. Apps, drivers and subsystems compile against a safe-only corlib surface with `unsafe` disabled | Most memory-safety bugs come from unsafe code; confining it to a small audited core keeps the rest of the OS memory-safe by construction. |
| D19 | Hot-plug | **Hot-plug is the normal device path**: an event-driven device tree, device capability trees with cascading revocation in the kernel, and every driver required to handle add, orderly removal and surprise removal | Devices present at boot use the same path as devices plugged in later, so hot-plug is tested on every boot. See §8.2. |
| D18 | Resource limits | **Quotas on everything a process can consume**: memory (including the kernel objects it causes to be allocated), threads, capabilities, IPC queue slots, CPU share | One misbehaving process can't exhaust the system (P3). |

### OS structure: kernel, subsystems, drivers

**Rule: if it can run in user mode, it does.** The OS is the whole picture below; the microkernel is only the bottom box. Everything outside the kernel is either a **subsystem** (a user-mode server that owns a policy area and exposes an IPC interface) or a **driver** (a shared system service that owns a kind of device or a format, plugs into a subsystem, is **loaded from disk at runtime once for the whole system**, and is reached over IPC; see §8.0).

**Terminology.** *Domain* (or *process*, at kernel level) means an isolated protection domain: its own address space, threads and capabilities, scheduled by the kernel. Apps, subsystems and drivers each run in one. A **driver domain** hosts exactly one driver, which serves all of its devices and all of its clients.

```
┌──────────────────────────────── user mode ─────────────────────────────────┐
│ Apps:        Shell · Terminal · FileManager · TextEditor · Settings          │
│ API subsystems: Native (dotOS API) · [later: POSIX · .NET CoreCLR]      │
│ Subsystems:  Init · Name · Process · Device(+Driver loading) · Storage ·     │
│              FileSystem(VFS) · Network · Input · Display(compositor) ·       │
│              Time · Power · ACPI (AML) · Config · Log · Package · Console    │
│ Drivers:     bus:      DtPlatform · PCI · xHCI · UsbHub (ACPI devices come   │
│                        from the ACPI subsystem)                              │
│              acpi:     AcpiButton · AcpiBattery · AcpiAc · AcpiThermal ·     │
│                        AcpiEvents                                            │
│  (loadable)  storage:  VirtioBlk · Nvme · Ahci · UsbStorage                  │
│              fs:       Fat32 · RamFs                                         │
│              input:    Ps2 (x86) · UsbHid                                    │
│              display:  BootFramebuffer · (VirtioGpu)                          │
│              network:  VirtioNet · E1000e · Igc · R8169/R8125 · UsbNet       │
│              misc:     Uart16550 · Pl011 · CmosRtc · Pl031Rtc · GoldfishRtc  │
├──────────────────────────────── kernel mode ───────────────────────────────┤
│ Kernel core (portable C#): memory · address spaces · threads · fair SMP     │
│   scheduler ·                                                                │
│   IPC · capabilities · IRQ→notification routing · syscalls · panic log       │
├──────────────────────────────────────────────────────────────────────────────┤
│ HAL:  x64 (APIC, IDT, x86 paging) │ arm64 (GIC, vectors, VMSAv8) │           │
│       riscv64 (PLIC/AIA, SBI, Sv39/Sv48)                                     │
└─────────────────────────────────────────────────────────────────────────────┘
```

**What stays in the kernel (and nothing else):** physical and virtual memory, address spaces, threads and the scheduler, IPC and notifications, capabilities, IRQ/MSI routing to notifications, the timer that drives preemption, the minimal ACPI/device-tree parsing needed to find the interrupt controllers, timers and CPUs, the syscall entry, and the early serial panic log. The kernel parses no filesystems, enumerates no buses, and contains no device drivers.

**Subsystems** (each one is a separate process; each is replaceable and restartable where its state allows):

| Subsystem | Owns | Its drivers |
|-----------|------|-------------|
| Init | Boot sequence, starting subsystems in order, supervision of subsystems | — |
| Name | Service registry: name → endpoint capability | — |
| Process | Spawning processes from ELF files, arguments, exit codes, waiting | — |
| Device | The device tree, driver matching, **loading/unloading drivers from disk**, restarting crashed drivers | Bus drivers (DtPlatform, PCI, xHCI, UsbHub) and the ACPI subsystem report child devices to it |
| ACPI | AML interpreter, ACPI namespace, device enumeration (`_HID`, `_CRS`), `_PRT` routing, SCI/GPE events, Embedded Controller, sleep states (§15). Runs on ACPI machines only | AcpiButton, AcpiBattery, AcpiAc, AcpiThermal, AcpiEvents |
| Storage | Block devices, partitions (GPT/MBR), block cache | VirtioBlk, Nvme, Ahci, UsbStorage |
| FileSystem | VFS: mount table, paths, file handles; picks a filesystem driver per volume | Fat32, RamFs |
| Input | Merged keyboard/pointer event stream, keymaps | Ps2, UsbHid |
| Display | Compositor, windows, cursor, input focus | BootFramebuffer, (VirtioGpu) |
| Network | TCP/IP stack, interfaces, routing, DNS, sockets, network permissions and firewall (§12) | VirtioNet, E1000e, Igc, R8169/R8125, UsbNet |
| Time | Wall-clock time, time zones, SNTP | CmosRtc, Pl031Rtc, GoldfishRtc |
| Power | Shutdown/reboot coordination, power profiles, CPU frequency and idle policy, device runtime power management (§13) | — (uses every driver's `Suspend`/`Resume`) |
| Config | Typed, schema-checked configuration store; each component reads and writes only its own section (§14) | — |
| Log | Structured logs from every component, kernel log, crash reports, tamper-evident security audit log (§14) | — |
| Package | Installs, updates and removes signed apps, drivers and system components atomically, with rollback (§14) | — |
| Console | Text console and shell before the GUI starts | Uart16550, Pl011 |
| **API subsystems** | The programming model apps see: Native now; POSIX and .NET CoreCLR later (see below) | — |

### Security model (P1)

- **Capabilities are the only authority.** A process can do exactly what the capabilities it holds allow, nothing more. There is no ambient authority: no global filesystem root, no "open any device", no superuser bypass in the kernel.
- **Least privilege by manifest.** Every app, driver and subsystem ships a manifest declaring the capabilities and services it needs. Its API subsystem (for apps) or the Device subsystem (for drivers) grants only what's declared and allowed by system policy, and nothing is inherited implicitly from the parent.
- **Scoped filesystem access.** Apps receive directory capabilities, not paths: by default only their own data directory, plus anything the user explicitly grants (for example through a file dialog run by a trusted system process). FAT32 has no permissions on disk, so the FileSystem subsystem enforces scoping.
- **Verified boot chain.** UEFI Secure Boot → signed Limine → hash-checked kernel and initrd → **signed drivers only**: the Device subsystem refuses any driver whose ELF and manifest aren't signed by a trusted key (the dotOS build key, plus keys the user explicitly enrols). Signing is mandatory from M11, not optional.
- **DMA confinement.** Each DMA-capable driver gets an IOMMU domain that covers only its own `DmaRegion`s (VT-d, AMD-Vi, SMMUv3, RISC-V IOMMU). On machines without an IOMMU, DMA-capable drivers are limited to the signed set and the system logs a warning at boot.
- **Exploit mitigations everywhere:** W^X for every mapping (kernel and user; JIT-style permission changes need an explicit capability right), ASLR for every process and KASLR for the kernel, guard pages, stack canaries, and per-architecture protections (x64: NX, SMEP, SMAP, CET shadow stacks where available; arm64: PXN/UXN, PAN, PAC/BTI where available; riscv64: SUM cleared, NX). Speculative-execution mitigations are applied per CPU and logged.
- **Strict kernel boundary.** Every syscall argument is validated; user memory is accessed only through checked copy-in/copy-out helpers (with SMAP/PAN enforcing it in hardware); the syscall layer is fuzzed in CI.
- **Kernel entropy** from hardware sources (RDRAND/RDSEED, `RNDR`, Zkr) mixed with timing jitter, used for ASLR, canaries and a random-number service.
- **Single-user (decided):** no user accounts or login. The security principal is the app or service identity (its signed manifest) plus the capabilities it holds; privileged actions need the owner's confirmation through the trusted prompt (§14.1). Accounts could be added later as a subsystem without changing the kernel.

### Memory safety (P2)

| Code | Rules | Enforcement |
|------|-------|-------------|
| **Apps, drivers, subsystems, GUI toolkit, apps' libraries** | **Safe C# only.** No `unsafe`, no pointers, no `Unsafe.*`/`MemoryMarshal`-style escape hatches. Hardware access goes through the SDK's safe wrappers (`RegisterBlock`, `DmaBuffer` exposing `Span<byte>`, `Irq`). | Built with `AllowUnsafeBlocks=false` against **`DotOS.Corlib.Safe`**, a reference surface of the corlib that doesn't contain the unsafe APIs. An analyzer double-checks, and the build signs only images built this way, so the Device and API subsystems refuse anything else. |
| **Trusted core**: kernel, HAL, user runtime and GC, SDK wrappers | `unsafe` allowed only in listed namespaces, each block small and wrapped behind a safe API. | C# 15's updated memory-safety rules (`LangVersion=preview`, feature `updated-memory-safety-rules`), so unsafe members push the obligation onto their callers and boundaries are explicit; an analyzer rejects `unsafe` outside the allow-list and generates an **unsafe inventory** that must be reviewed on every change. |

- Safe C# under NativeAOT is memory safe apart from bugs in the runtime itself: array and span accesses are bounds-checked, there's no use-after-free (the GC owns lifetimes in user mode), and no uninitialized memory.
- **Defence in depth:** language safety stops most bugs from happening; hardware isolation (D5) and one-owner pages (P4) contain the ones that slip through, including in the trusted core and in any malicious binary that bypassed the build.
- The kernel stays as small as the microkernel design allows, because it is the one component where a memory-safety bug can't be contained.

### Physical memory ownership (P4)

- **Invariant:** every physical page belongs to exactly one owner: the kernel, one process, or a device (DMA, MMIO) through exactly one driver. The kernel refuses any mapping that would put a page in a second address space.
- **Move-only memory capabilities:** a `MemoryObject` capability can't be duplicated. Sending it over IPC *moves* it: the kernel unmaps it from the sender (with TLB invalidation on every CPU) before the receiver can map it.
- **How data moves between processes:**
  - small messages: copied by the kernel through registers and each thread's private IPC buffer page;
  - bulk data: **buffer transfer**: the producer fills pages it owns and transfers them; the consumer later transfers them back (or frees them). This keeps zero-copy without shared mappings;
  - **buffer loans** for "fill this for me" requests: the client transfers empty pages to the server, the server fills and returns them.
- **Zeroing:** pages are zeroed when freed and before they're handed to a new owner, unless ownership moves through a transfer, where the content is the point. No data leaks between processes through recycled memory.
- **MMIO and framebuffers** belong to exactly one driver or subsystem at a time (for example, the BootFramebuffer driver transfers the framebuffer's `MmioRegion` to the Display subsystem).
- **Consequences, accepted deliberately:**
  - no shared-memory IPC or rings: buffer queues pass page ownership instead, with notifications as doorbells;
  - `fork()` (for a future POSIX subsystem) can't use copy-on-write sharing; `MemClone` makes an eager copy, or a lazy *copy-on-touch*, where the original pages are held by the kernel and each process gets a private copy on first access, never a shared mapping;
  - POSIX `MAP_SHARED` between processes and SysV shared memory can't be supported as real sharing; a future POSIX subsystem would emulate them with copying or report them as unsupported.

### Fault isolation and recovery (P3)

- **Every process is a fault domain.** A crash (fault, failed assertion, unhandled exception, quota exceeded) ends only that process. The kernel reclaims its memory, capabilities and threads, and notifies its supervisor.
- **Nobody hangs on a dead process.** When a server dies, the kernel completes every pending call to it with `PeerDied`; transferred buffers in flight are returned to their senders or freed. Servers reply through one-shot reply capabilities, and receive queues are bounded per client, so a hostile client can't block or flood a server.
- **Supervision tree:** Init supervises the system subsystems; the Device subsystem supervises drivers; API subsystems supervise apps. Each supervisor restarts with back-off and gives up (marking the component failed) after repeated crashes.
- **Restartable subsystems.** Subsystems keep durable state outside their process or can rebuild it: Storage flushes and re-reads partitions, FileSystem re-mounts and clients re-open their handles, Display asks clients to re-present their windows, Input re-subscribes its sources. Client libraries reconnect through Name transparently where the API allows.
- **Quotas (D18)** stop one process exhausting memory, threads, kernel objects or CPU time.
- **Init** is the one user process whose loss can't be recovered in place; it's kept tiny, safe C#, and its failure triggers a controlled reboot after flushing storage, never a hang.
- **The kernel stops only for its own bugs.** No user input (syscall arguments, IPC contents, faults) may crash it; this is fuzzed in CI.
- **Proved continuously:** a chaos test in CI kills random apps, drivers and subsystems during workloads, and the system must keep running and recover (§18).

### Process and thread scheduling

Many applications run at once, and the scheduler spreads work over **every core and hardware thread** the machine has, fairly.

- **All CPUs from early on.** Secondary CPUs are started in M5 (through Limine's MP support), so every later milestone runs and is tested multi-core.
- **Fair scheduling, EEVDF-style** (the model behind Linux's current scheduler): each runnable thread has a weight; the scheduler always picks the eligible thread with the earliest virtual deadline, so CPU time is shared in proportion to weight while short-running interactive threads still get low latency. Time slices are dynamic, not fixed ticks.
- **Fair between applications, not just threads.** Scheduling is hierarchical: CPU time is first divided fairly between domains (apps, subsystems, drivers), then between the threads inside each domain. An app that starts 100 threads gets the same share as an app with one thread, unless policy gives it a larger weight. This is also how the CPU quota (D18) is enforced.
- **IPC-aware accounting.** On a synchronous IPC call the client's scheduling context is *lent* to the server for the duration of the call (seL4 MCS-style), so time a subsystem or driver spends serving a request is charged to the app that asked. Busy apps can't hide their CPU use inside shared services, and services can't starve.
- **Per-CPU run queues with load balancing.** Each CPU has its own queue (no global lock); idle CPUs pull work from busy ones, and periodic balancing evens out load. Wake-ups prefer the CPU where the thread last ran (warm cache) unless that CPU is busy.
- **Topology-aware.** The scheduler knows which hardware threads share a core (SMT/Hyper-Threading), which cores share a cache, and NUMA nodes, and spreads load across physical cores before stacking SMT siblings. **Hybrid CPUs** (Intel P-cores/E-cores, Arm big.LITTLE/DynamIQ) are supported: performance and efficiency classes from CPUID leaf `0x1A` / Intel Thread Director hints, or ACPI PPTT and DT `capacity-dmips-mhz` on arm64; demanding threads go to fast cores, background work to efficient ones.
- **Scheduling classes:** *real-time* (fixed priority, bounded, for interrupt-handling threads in drivers, audio and the compositor's frame thread; needs a capability right and has a CPU budget so it can't monopolise a core), *normal* (the fair class, almost everything), and *idle* (runs only when nothing else wants the CPU).
- **Interactive responsiveness:** the focused window's app and input-handling threads get a latency boost through the Display and Input subsystems (via a capability-guarded hint), not through guesswork in the kernel.
- **Affinity and isolation:** threads can be pinned or restricted to CPU sets by policy; interrupts are spread across CPUs and steered towards the CPU running the driver thread that handles them.
- **Tickless:** no periodic timer tick when a CPU is idle or running a single thread; one-shot timers are programmed for the next deadline, which also saves power (§13).
- **Fault isolation (P3):** a spinning app can't stall the system; it only consumes its fair share, and its CPU quota caps it.

### Firmware requirements: UEFI only

| Requirement | Detail |
|-------------|--------|
| UEFI firmware, all architectures | x86_64: the PC's UEFI firmware (OVMF in QEMU). arm64: UEFI from the vendor or edk2. riscv64: OpenSBI plus a UEFI layer (edk2, or U-Boot's UEFI implementation). **The one exception is the Raspberry Pi 3 and Zero 2 W boards (M17)**, which have no UEFI: the Pi's own firmware loads dotOS's boot shim, which hands the unchanged kernel the same Limine boot protocol (see "Raspberry Pi boot" below; decided 2026-12-19). |
| **CSM disabled** | No legacy BIOS path at all. CSM should be off in firmware setup: with CSM on, some PCs load legacy video option ROMs and offer no GOP framebuffer, which the GUI depends on. |
| GPT boot disk with an EFI System Partition | The boot disk is GPT with a FAT32 ESP. dotOS images contain no MBR boot code and no BIOS boot stages, so they can't legacy-boot even by accident. (The Storage subsystem can still *read* MBR-partitioned data disks such as USB sticks.) The Raspberry Pi boot medium is the exception: the Pi's boot ROM reads only an MBR partition table, so its SD card has an MBR table with one FAT32 partition, and still no boot code. |
| GOP framebuffer | Before `ExitBootServices`, the UEFI Graphics Output Protocol sets the display mode and a linear framebuffer. GOP itself is a boot service and is gone afterwards, but the framebuffer it configured stays valid and is what the console and GUI use (§10). The chosen mode must provide a linear framebuffer (not `PixelBltOnly`). |
| Firmware tables via UEFI | ACPI tables (x86_64, arm64 servers) and the device tree (arm64 boards, riscv64) are found through the UEFI configuration table, which Limine passes on. |
| Kernel enforces it | The kernel asks Limine for the firmware type at boot and halts with a clear message on the console if it was not started through UEFI, except when the Raspberry Pi boot shim started it on a Pi (M17), which says so in the same response. |
| Secure Boot | Works once the owner has enrolled the certificate of their own builds; not required. Limine is signed and checks `limine.conf`, the kernel and the initrd (#106). |
| UEFI runtime services | Not used initially; the kernel does not call firmware after `ExitBootServices`. A later Firmware subsystem may use runtime services (variables, `ResetSystem`) through `SetVirtualAddressMap`. |

**Boot: initrd first, then the disk.** Some drivers are needed to reach the disk at all, so a small **boot driver set** travels in the initrd (driver manifests marked `BootStart = true`; `build/build.sh` collects them automatically):

1. UEFI firmware starts Limine (`EFI/BOOT/BOOT<arch>.EFI` on the ESP). Limine loads `kernel.elf` and `initrd.tar` for the running architecture, calls `ExitBootServices` and jumps to the kernel. The kernel starts **Init** from the initrd. Init starts Name, Log, Process, Device, Storage and FileSystem from the initrd, plus the ACPI subsystem on ACPI machines.
2. Device loads the boot-start drivers from the initrd: DtPlatform on device-tree machines (on ACPI machines the ACPI subsystem enumerates the platform devices), PCI, and the storage drivers (VirtioBlk, Nvme, Ahci; plus xHCI + UsbHub + UsbStorage when booting from USB); and the console's (serial ports, PS/2 keyboard, boot framebuffer), so that there is a shell when the disk cannot be read. FileSystem brings up Fat32 from the initrd too.
3. FileSystem mounts the **system volume** at `/`: the partition Limine loaded the kernel from, by its unique GUID, which the kernel tells Init (#77). Every other volume is at `/Volumes/<name>`.
4. Device switches its driver source to `/System/Drivers` and loads everything else on demand. Init then starts Config, Package, Network, Input, Display, Time, Power and Console.
5. From then on, hot-plug (for example a USB device arriving) also loads drivers from disk.

**Raspberry Pi boot** (M17; decided 2026-12-19). On the Pi 3B, 3B+, 3A+ and Zero 2 W, the SD card holds an MBR table and one FAT32 partition with the Pi firmware (`bootcode.bin`, `start.elf`, `fixup.dat`; fetched at build time from a pinned raspberrypi/firmware release and checked by SHA-256, never committed), `config.txt`, the boot shim with the arm64 kernel in it as `kernel8.img`, and the initrd, which the firmware loads beside it (`initramfs … followkernel`). The shim, our own code, reads the memory map from the device tree the firmware passes, builds the page tables, higher-half direct map and kernel mapping Limine would, starts the secondary cores from their spin tables, takes the framebuffer from the firmware's mailbox, drops to EL1 and jumps to `kernel.elf` with Limine-protocol responses: all that the kernel sees of it is another firmware type. The SD card boots on every board; the system then runs from a USB drive (its system volume and drivers), since the Zero 2 W's ROM cannot boot from USB. No UEFI runs on the Pis, so their Secure Boot story is designed separately later.

**One disk boots all three architectures.** The ESP holds Limine for each (`BOOTX64.EFI`, `BOOTAA64.EFI`, `BOOTRISCV64.EFI`), one kernel and initrd per architecture, and one ELF per architecture inside each driver package (§8.1).

### Application API layers (API subsystems)

Modelled on Windows NT's environment subsystems: the kernel ABI is a **private, low-level interface**, and the API an application programs against is provided by an **API subsystem**. Each API subsystem has two halves:

- a **client library** linked into the app (for the native API: `DotOS.Api`, the C# library apps use for files, processes, windows, input, IPC);
- a **subsystem server** that owns the semantics the kernel doesn't know about (for POSIX later: PIDs, process groups, signals, `fork`/`exec`, file-descriptor tables, `/dev`, ttys).

```
 Native app ──DotOS.Api──▶ Native API subsystem ─┐
 POSIX app  ──libc (later)───▶ POSIX subsystem ──────┼──▶ system subsystems (Process, FileSystem, Display, Input, Name, …)
 .NET app   ──CoreCLR + PAL──▶ .NET subsystem ───────┘              │
     (later)                     (builds on POSIX)                  ▼
                                                        kernel ABI (private): IPC, memory, threads, capabilities
```

**How an app gets its API subsystem:** every executable carries an ELF note (`.note.dotos.subsystem` = `native` | `posix` | `dotnet`). The Process subsystem reads it and hands process creation to that API subsystem, which sets up the initial address space, its runtime library, the environment and the capabilities the app gets (normally only an endpoint to its API subsystem and a few service endpoints, never raw hardware capabilities).

**Native API subsystem (built now, M8–M9):** deliberately thin. Most calls in `DotOS.Api` are generated IPC proxies straight to the system subsystems; the server part handles app registration, environment, arguments, and app-level policy (which services an app may reach).

**Later API subsystems, and what they need from the kernel:** the kernel ABI includes, from the start, the primitives these personalities need, so adding them later needs no kernel redesign:

| Primitive | Needed for | Plan |
|-----------|------------|------|
| Address-based wait/wake (`FutexWait`/`FutexWake`) | pthreads, CoreCLR's synchronization, also the native runtime's locks | Implemented in M7 |
| Thread suspend + read/write register state (`ThreadSuspend`, `ThreadGetState`, `ThreadSetState`) | CoreCLR GC thread suspension and hijacking, debuggers, POSIX signal delivery; also the native GC (M8) | Implemented in M7 |
| **Exception ports**: hardware faults delivered as IPC messages to a handler that can fix up and resume the faulting thread | POSIX signals (SIGSEGV, SIGFPE, …), CoreCLR NullReferenceException/stack-overflow handling, debuggers | Implemented in M7 |
| Memory protection changes including execute (`MemProtect` with W^X policy per process) | JIT-compiled code in CoreCLR | Implemented in M2/M7; W^X relaxation is a per-process capability right |
| Clone of an address space or memory object (`MemClone`): eager copy, or lazy copy-on-touch (never a shared mapping, P4) | `fork()` | ABI reserved in M7, implemented with POSIX |
| User-mode pagers: page faults on a memory object forwarded to a pager endpoint, which supplies pages by ownership transfer | `mmap` of files (private mappings), swap later | Memory objects designed with a pager hook in M7; implemented with POSIX |
| *(deliberately absent)* shared mappings between processes | POSIX `MAP_SHARED`, SysV shm | Not supported (P4); emulated by copying or reported as unsupported |

**POSIX subsystem (later, M16):** the server written in C#; the client side is a C library (for example a port of musl whose system-call layer sends IPC instead of Linux syscalls). This would be the first place dotOS hosts non-C# binaries.

**.NET CoreCLR subsystem (later, M16):** runs stock .NET apps (JIT or NativeAOT with the real BCL). CoreCLR's platform layer on Unix expects POSIX (mmap, pthreads, signals, dlopen), so this builds on the POSIX subsystem plus a dotOS target for the runtime's PAL and `System.Native` shims, rather than reimplementing them. A Linux-syscall emulation subsystem is the alternative if running unmodified Linux builds of .NET turns out to be easier.

## 3. HAL design

### 3.1 Contract

The HAL is a set of C# interfaces with `static abstract` members in `src/Kernel/Hal/Contracts`, one per contract. Each architecture implements each contract with one sealed class that is never instantiated (a C# `static class` cannot implement an interface). An architecture-specific file in each kernel build maps one global alias per contract to that architecture's class (decided 2026-12-16):

```csharp
// Hal/Contracts/IHalMmu.cs, as built in M2 (roots are physical addresses; ASIDs arrive with M6,
// cross-CPU invalidation with M5)
internal unsafe interface IHalMmu
{
    static abstract bool Initialise(PageTableMemory memory);   // frames for tables, through the direct map
    static abstract PhysAddr CurrentRoot { get; }
    static abstract bool TryCreateRoot(out PhysAddr root);
    static abstract MapResult Map(PhysAddr root, VirtAddr va, PhysAddr pa, PageFlags flags, PageSize size);
    static abstract UnmapResult Unmap(PhysAddr root, VirtAddr va, PageSize size);
    static abstract bool Translate(PhysAddr root, VirtAddr va, out PhysAddr pa, out PageFlags flags, out PageSize size);
    static abstract void Activate(PhysAddr root);
    static abstract void InvalidateLocal(VirtAddr va);
    // ...plus FormatName and SupportsPageSize
}

// Hal/X64/HalSelect.cs   (compiled only when KernelArch == x64)
global using HalMmu = DotKernel.Hal.X64.X64Mmu;       // sealed class X64Mmu : IHalMmu

// Kernel core calls the HAL statically, with no virtual dispatch:
HalMmu.Map(KernelAddressSpace.Root, va, pa, PageFlags.Read | PageFlags.Write, PageSize.Size4K);
```

A compile-time check, `HalCheck.Verify<TCpu, TTrap, …>()` with one type parameter per contract, each constrained to its interface (`where TCpu : IHalCpu`) and called with the aliases, makes the build fail if an architecture lacks an alias or a member. **Contracts are added when first used:** M1 defines `IHalCpu`, `IHalTrap` and `IHalPlatform`, and M2 `IHalMmu`; each later milestone adds the contracts it implements (`IHalMmu` in M2, `IHalIrq` and `IHalTimer` in M4, `IHalContext` and `IHalSmp` in M5, `IHalSyscall` in M6) and extends the check, so no signature is fixed before code needs it. The table lists the full set.

| Contract | Responsibility |
|----------|----------------|
| `IHalCpu` | Feature detection, enable FP/SIMD, interrupts on/off, idle/halt, memory barriers, cache maintenance, CPU id, per-CPU pointer, the hardware random number generator and a free-running counter (for boot entropy, M3) |
| `IHalMmu` | Page-table format, portable `PageFlags` (R/W/X/User/Global + cache mode: WriteBack, WriteCombining, Uncached, Device), activation, ASIDs, TLB invalidation |
| `IHalTrap` | Trap/exception/interrupt entry and the saved register frame, fault decoding (address, access type) into a portable `FaultInfo`, and reading and writing a user thread's registers in that frame (M7) |
| `IHalContext` | Thread context creation, context switch, FP/SIMD state save/restore, user-mode entry |
| `IHalSyscall` | Syscall entry and exit; mapping of the arch registers onto the portable syscall frame |
| `IHalIrq` | Interrupt controller: enable/disable/ack/EOI, priorities, routing to a CPU, MSI address/data allocation |
| `IHalTimer` | Monotonic clock source, per-CPU one-shot timer for preemption |
| `IHalSmp` | CPU enumeration, starting secondary CPUs (via Limine MP), IPIs |
| `IHalPlatform` | Early console, platform description from ACPI/DT (just enough for the above), power-off/reset |

### 3.2 Per-architecture implementations

| | x86_64 | arm64 | riscv64 |
|-|--------|-------|---------|
| Privilege levels | ring 0 / ring 3 | EL1 / EL0 | S-mode / U-mode (OpenSBI in M-mode) |
| Traps | IDT, TSS + IST stacks | `VBAR_EL1` vector table | `stvec`, `scause`/`stval` |
| Syscall instruction | `syscall` / `sysret` | `svc #0` / `eret` | `ecall` / `sret` |
| Interrupt controller | LAPIC/x2APIC + IOAPIC | GICv2 or GICv3; on the Raspberry Pi 3 and Zero 2 W (M17), the BCM2836 per-core local controller and the BCM2835 ARM interrupt controller | PLIC, or AIA (APLIC + IMSIC) |
| MSI for PCI | LAPIC MSI | GICv3 ITS (or GICv2m) | IMSIC (AIA); without AIA, INTx routed through the DT `interrupt-map` to the PLIC |
| Timer | LAPIC timer, TSC clock (HPET to calibrate) | Generic timer (`CNTV_*`) | `time` CSR; Sstc `stimecmp` or SBI `set_timer` |
| IPIs | LAPIC ICR | GIC SGIs | IMSIC or SBI IPI |
| Paging | 4-level (5-level optional), PCID | VMSAv8-64, 4 KiB granule, TTBR0/TTBR1, ASIDs | Sv48 (Sv39 fallback), ASIDs |
| Write-combining for framebuffer | PAT | MAIR Normal-NC | Svpbmt `NC` if present, otherwise as the platform's PMAs allow |
| TLB shootdown | IPI + `invlpg` | `TLBI ...IS` (hardware broadcast) | SBI remote `sfence.vma` or IPI |
| FP/SIMD state | XSAVE (SSE/AVX) | FP/SIMD Q0–Q31 (SVE later) | F/D via `sstatus.FS` (V later) |
| Per-CPU pointer (kernel) | GS base + `swapgs` | `TPIDR_EL1` | `tp`, swapped with `sscratch` on trap entry |
| User TLS register | FS base | `TPIDR_EL0` | `tp` |
| Platform description | ACPI | ACPI (servers, QEMU) or DT (boards) | DT (ACPI where firmware offers it) |
| Firmware services | UEFI only until ExitBootServices | PSCI (CPU on/off, power-off) | SBI (timer, IPI, remote fence, reset, debug console) |
| Early console | COM1 16550 (port I/O) | PL011 UART | SBI debug console (needs no MMIO mapping); NS16550A later |
| .NET 11 instruction baseline | x86-64-v2 | ARMv8.0-A | RV64GC (community-supported, see §20) |

### 3.3 What the architecture difference means outside the kernel

- **Syscall ABI:** identical numbers, struct layouts and semantics on all three (all LP64, little-endian). Only the entry instruction and register mapping differ, hidden in the per-arch syscall stub of the user runtime (§7).
- **Drivers:** written once. `Sdk.Drivers` offers `RegisterBlock` (MMIO everywhere, port I/O on x86 only), `Irq` (independent of the controller), and `DmaBuffer` with `SyncForDevice/SyncForCpu` (no-ops on cache-coherent platforms, cache maintenance on non-coherent arm64/riscv64 SoCs).
- **Architecture-specific drivers** exist only where the hardware does: Ps2 and CmosRtc on x86; Pl011 and Pl031Rtc on arm64 boards and QEMU `virt`; GoldfishRtc on QEMU riscv64 `virt`. Everything PCI-based (virtio, NVMe, AHCI, xHCI) is shared.
- **Memory ordering:** arm64 and riscv64 are weakly ordered. All code touching memory that other CPUs or devices access (buffer queues, the GC, MMIO, DMA descriptors) uses `Volatile`/`Interlocked` and the SDK's barriers, never x86-only assumptions.

## 4. Toolchain and build pipeline

**The build host is not fixed.** The plan assumes no particular operating system or CPU for the machine that builds, runs and debugs dotOS. Any host that provides the tools below can do it; nothing in the build may depend on one host's paths, package manager or shell beyond what is listed here.

**Required on the build host:** the .NET 11 SDK; bash 4.4 or later, because the build scripts are bash (from Homebrew on macOS, and from MSYS2 on Windows, whose tools they use there); LLVM (`clang`, `ld.lld`, `llvm-objcopy`, `llvm-objdump`); QEMU (`qemu-system-x86_64`, `qemu-system-aarch64`, `qemu-system-riscv64`) with its UEFI firmware (OVMF for x64, edk2 `aarch64` for arm64, OpenSBI + edk2 `riscv64` for RISC-V), found through QEMU's firmware descriptors; `mtools` and `sgdisk` to build the disk image without elevated rights; Limine binaries, fetched by the build. Optional: `gdb-multiarch` (or a GDB built for the target architecture). For riscv64 only: the riscv64 cross-JIT, which ILCompiler's package lacks; `build.sh` builds it once from pinned `dotnet/runtime` source, which needs `git`, `cmake`, `make` and `python3` and a Linux host (WSL on Windows) ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Toolchain#riscv64-jit)).

**Pipeline per image and architecture:**
```
C# sources ──csc──▶ Image.dll ─┐
DotOS.Corlib.dll ──────────┼─ ilc --targetos linux --targetarch {x64|arm64|riscv64}
                               │      --systemmodule DotOS.Corlib ──▶ Image.o (ELF)
arch/*.S ──clang --target={x86_64|aarch64|riscv64}-unknown-elf -c──▶ stubs.o
                               └─ ld.lld -nostdlib -static -T <arch>.ld   (user images: -pie) ──▶ kernel.elf / driver.elf / app.elf
```

**Confirmed in M0** (details and flags: [toolchain](https://github.com/bizzehdee/dotOS/wiki/Toolchain)):
- C# compiles to IL with plain `dotnet build`. Every project that goes into an image imports `src/Directory.Build.props`: `NoStdLib`, `NoConfig`, `DisableImplicitFrameworkReferences`, `RuntimeMetadataVersion=v4.0.30319`, `AllowUnsafeBlocks`, `LangVersion=preview`, `UseRuntimeAsync=false`, warnings as errors. The kernel project takes `KernelArch` (`x64` | `arm64`) and compiles `Core/**`, `Hal/Common/**` and that architecture's `Hal/<Arch>/**` only.
- `build/build.sh` calls `ilc` directly with `--systemmodule:DotOS.Corlib --targetos:linux --targetarch:<arch> --nativelib -O -g` and an explicit instruction-set baseline. The SDK's `PublishAot` targets cannot be used: they require the implicit framework references that a custom system module has to disable.
- ILCompiler is pinned to the exact version the SDK bundles (11.0.1 for SDK 11.0.101, the 11.0.1 security release, pinned in `global.json`) through `build/ilcompiler/IlCompiler.Restore.csproj`, for whatever host RID the build runs on.
- C# 15's `updated-memory-safety-rules` feature is accepted but not enforced by SDK 11.0.100 or 11.0.101, so it is not set yet; it becomes an audit aid once the compiler enforces it (§2, "Memory safety").

**Build scripts (`build/`, bash):**
- `build.sh --arch x64|arm64|riscv64|all`: builds everything and assembles `out/esp/` (Limine for each architecture, `limine.conf`, `boot/<arch>/kernel.elf`, `boot/<arch>/initrd.tar`, `System/Drivers/...`, `System/Apps/...`) and a raw disk image.
- `run.sh --arch ...`: starts the right QEMU (§18 has the command lines).
- `debug.sh --arch ...`: the same with `-s -S -d int` and a matching GDB script.

> ⚠ **.NET 11 raised the x86 AOT baseline to x86-64-v2** (SSE3/SSSE3/SSE4.1/SSE4.2/POPCNT/CX16). QEMU's default `qemu64` CPU lacks some of these, so **always pass `-cpu max`** (or `host` under an accelerator). For arm64 the baseline stays ARMv8.0-A.

## 5. Repository layout

```
dotos/
  build/                     build.sh, run.sh, debug.sh, firmware/Limine fetch scripts, limine.conf
  src/
    Corlib/                  DotOS.Corlib: minimal System.* types and attributes (RuntimeExport, RuntimeImport, …)
    Corlib.Safe/             reference assembly: the safe-only surface of the corlib that apps, drivers and subsystems compile against
    Abi/                     Shared by kernel and user: syscall numbers, capability types, message layout, BootInfo
    Kernel/
      Core/                  portable kernel
        Rt/                  runtime helpers ILC needs (allocation, write barriers, casting, memset/memcpy, throw→panic)
        Mm/                  physical frame allocator, address spaces, kernel slabs
        Sched/               threads, run queues, timers
        Caps/                capability tables, kernel object types, rights, revocation
        Ipc/                 endpoints, notifications, message transfer
        Irq/                 IRQ → notification routing, MSI bookkeeping
        Syscalls/            portable syscall dispatch
        Elf/                 minimal ELF loader for Init
        Debug/               panic, backtraces (frame pointers; DWARF CFI on x64), symbol lookup
      Hal/
        Contracts/           IHal, IHalCpu, IHalMmu, IHalTrap, IHalContext, IHalSyscall, IHalIrq, IHalTimer, IHalSmp, IHalPlatform
        Common/              Limine protocol structs, flattened device tree parser, minimal ACPI (MADT, GTDT, HPET, SPCR, MCFG lookup)
        X64/                 *.S + C#: GDT/TSS/IDT, LAPIC/IOAPIC, x86 paging + PAT, XSAVE, syscall, COM1, ICpuVendor (Amd/Intel)
        Arm64/               *.S + C#: exception vectors, GICv2/v3 (+ITS), the Raspberry Pi's BCM2836/2835 controllers (M17), generic timer, VMSAv8 paging + MAIR, PSCI, PL011
        RiscV64/             *.S + C#: trap vector, PLIC/APLIC/IMSIC, SBI calls, Sv39/Sv48 paging, NS16550/SBI console
      Linker/                x64.ld, arm64.ld, riscv64.ld
    User/
      Runtime/               user system module extras: syscall stubs (per arch), heap, GC, ELF TLS setup, entry point, BCL subset
      Sdk/                   IPC client/server library + IPC source generator
      Sdk.Drivers/           driver framework: IDriver lifecycle, RegisterBlock, Irq, DmaBuffer, manifest attributes
      Interfaces/            IPC contracts between subsystems and drivers (IBusDriver, IBlockDevice, IFileSystemDriver, IInputSource, IDisplayDevice, IClock, …)
      Api/                   DotOS.Api: the native API client library apps link against
      Subsystems/
        Init/  Name/  Process/  Device/  Storage/  FileSystem/  Network/  Input/  Display/  Time/  Power/  Console/
        Acpi/                AML interpreter, namespace, EC, ACPI device enumeration, events
        Config/  Log/  Package/
        ApiNative/           native API subsystem server
        (ApiPosix/, ApiDotNet/ reserved for later API subsystems)
      Drivers/               every driver builds to /System/Drivers/<name>/<arch>/<n>.tar
        Bus/        DtPlatform/  Pci/  Xhci/  UsbHub/
        Acpi/       AcpiButton/  AcpiBattery/  AcpiAc/  AcpiThermal/  AcpiEvents/
        Storage/    VirtioBlk/  Nvme/  Ahci/  UsbStorage/ (bulk-only + SCSI)
        Fs/         Fat32/ (full read/write, LFN)  RamFs/
        Input/      Ps2/ (x86 i8042: keyboard + mouse)  UsbHid/ (boot protocol + report descriptors)
        Display/    BootFramebuffer/  (VirtioGpu/)
        Net/        VirtioNet/  E1000e/  Igc/  R8169/  UsbNet/ (CDC-ECM/NCM)
        Misc/       Uart16550/  Pl011/  CmosRtc/  Pl031Rtc/  GoldfishRtc/
      Gui/                   C# toolkit: drawing, fonts, widgets, layout, window client protocol
      Apps/                  Shell, Terminal, FileManager, TextEditor, Settings
  tools/
    Analyzers/               Roslyn analyzers: no hidden allocations in the kernel (DK0001, since M2); no [ThreadStatic] in the kernel; no x86-only APIs outside Hal/X64;
                             no `unsafe` outside the trusted-core allow-list; generates the unsafe inventory
    Sign/                    signs kernel, initrd, drivers and apps with the build key (only images built under the safe rules)
  tests/
    Host/                    xUnit on normal .NET: allocators, page-table builders (all three formats), ELF/FDT/ACPI parsers, cap tables, IPC codecs, GC, FAT32
    Integration/             launches QEMU headless for each architecture and asserts on serial output + exit code
    RuntimeHelperProbe/      compiled by ILC, never linked: records the runtime helpers ILC demands per architecture
```

Code with no hardware dependency (allocators, parsers, page-table construction, capability logic, IPC codecs, FAT32) is written against the subset of APIs both corlibs provide. It is compiled **twice**: into the kernel or user images, and into `tests/Host` against the real BCL.

## 6. Milestones

The milestones build the OS bottom-up in four phases:

| Phase | Milestones | Result |
|-------|------------|--------|
| **Foundation** | M0–M0-RV | Toolchain proven; C# boots on every architecture |
| **Microkernel** | M1–M7 | A working kernel: memory, all CPUs with the fair scheduler, user mode, capabilities, IPC |
| **Operating system** | M8–M14 | Runtime and GC, API subsystem, system subsystems, ACPI, drivers from disk, storage and FAT32, USB, networking, GUI and apps: a usable OS |
| **Maturity** | M15–M17 | Power management, Secure Boot, further hardening, later API subsystems (M16, stretch), and real hardware: the riscv64 board (M15), the Raspberry Pis and AMD/Intel PCs (M17) |

Security, memory safety and fault isolation (P1–P4) are not a phase: every milestone's exit criteria include them.

**Architecture policy:** x86_64 leads. arm64 is active from M0 and riscv64 from M0-RV. Every kernel milestone (M1–M8) must pass its exit test on **all active architectures** before the next kernel milestone closes; an architecture may lag the leader by at most one milestone. This keeps the HAL honest from the start instead of retrofitting it.

### M0: Toolchain spike (x64 + arm64)
- [x] A minimal `DotOS.Corlib` (Object, ValueType, String, Array, primitive types, Span, the attributes ILC requires).
- [x] ILC emits `linux-x64` and `linux-arm64` ELF objects on the build host.
- [x] A linker script per architecture; Limine boots `kernel.elf` on QEMU (q35+OVMF, `virt`+edk2) and C# prints "Hello from C#" on the serial port. Flags, image layout and QEMU command lines are in [the wiki](https://github.com/bizzehdee/dotOS/wiki/Assembly-and-linking#assembly-and-the-link); checked by `BootTests` and `GdbSourceSteppingTests`.
- [x] Record the exact list of runtime helpers and C symbols (`memset`, `memcpy`, …) ILC demands in .NET 11 for each architecture. The new shared interface-dispatch helper changes this list compared with older zerosharp/MOOS examples. Recorded in [wiki, Runtime helpers](https://github.com/bizzehdee/dotOS/wiki/Runtime-helpers#the-two-kinds-of-helpers) and checked by `RequiredSymbolsTests` against `build/ilc-native-symbols/`.
- [x] Inspect the generated x64 code to confirm RyuJIT does not use the SysV red zone (§20). Confirmed for ILC 11.0.0 in [wiki, Red zone](https://github.com/bizzehdee/dotOS/wiki/Toolchain#red-zone); `RedZoneTests` keeps it true.
- **Exit:** reproducible `build.sh --arch x64` and `--arch arm64` that print from C# under QEMU, with GDB source-level stepping working. The working flags go in [the wiki](https://github.com/bizzehdee/dotOS/wiki/Toolchain).

### M0-RV: RISC-V toolchain gate
- [x] Build ILCompiler with the riscv64 JIT from `dotnet/runtime` (or use a community build), pinned to the same .NET 11 version. Done: built from source at the ILCompiler tag (`build/clrjit.env`, `build/lib/clrjit.sh`; decided 2026-12-16 over a community binary), and the runtime helper probe compiles for riscv64; see [wiki, riscv64 JIT](https://github.com/bizzehdee/dotOS/wiki/Toolchain#riscv64-jit).
- [x] Boot the hello-world kernel on `qemu-system-riscv64 -machine virt` (OpenSBI + edk2 + Limine) and print through the SBI debug console. Done (#7), and brought to M1 level with it (decided 2026-12-16): CPU detection from the device tree, traps, panics, and every boot, trap, panic and GDB test on riscv64. See [toolchain](https://github.com/bizzehdee/dotOS/wiki/Assembly-and-linking#entry-stubs).
- **Exit:** riscv64 joins the active set. **If the gate fails**, riscv64 is deferred: the HAL contract still keeps it in mind (no x86/arm-only assumptions in the core), and the gate is retried on the next .NET release.

### M1: HAL contract and early bring-up
- [x] Define the HAL contracts (§3.1) and the compile-time completeness check. `IHalCpu` and `IHalPlatform` in `src/Kernel/Hal/Contracts/`, with one class per architecture selected in `Hal/<Arch>/HalSelect.cs` and checked by `HalCheck.Verify`; later tasks add their members.
- [x] Per architecture: entry from Limine onto our own stack, the UEFI firmware-type check (halt if not booted through UEFI), early console, CPU feature detection (on x64 also the vendor, AMD or Intel, and the x86-64-v2 check; `ICpuVendor` arrives with topology in M5), FP/SIMD enable (x64: CR0/CR4/XCR0; arm64: `CPACR_EL1`; riscv64: `sstatus.FS`), and protections (x64: NX/SMEP/SMAP/WP; arm64: PAN, WXN; riscv64: `sstatus.SUM` cleared by default). Done for x64 and arm64 in `Hal/X64/X64Cpu.cs`, `Hal/Arm64/Arm64Cpu.cs` and `Core/Boot/`: the boot log lists the CPU, its features and the memory map, checked by `BootTests` and `CpuModelTests`. riscv64 done in M0-RV (#7): `Hal/RiscV64/RiscV64Cpu.cs` reads the vendor through SBI and the ISA from the device tree, since S-mode cannot read `misa`.
- [x] Trap handling per architecture with a portable register dump and fault decoding. Done for x64 and arm64: `IHalTrap` in `Hal/Contracts/`, the tables and stubs in `Hal/X64/` and `Hal/Arm64/`, and the dispatcher in `Core/Traps/`; `TrapTests` raises four kinds of fault on purpose. riscv64 done in M0-RV (#7): `Hal/RiscV64/TrapEntry.S` and `RiscV64Trap.cs`, which tells a missing page from a forbidden access by walking the page tables.
- [x] Panic: a backtrace symbolized from the kernel's own ELF symbol table. arm64 walks frame pointers; x64 unwinds with the kernel's `.eh_frame` (DWARF CFI), because RyuJIT gives most x64 functions no frame pointer. Done for x64 and arm64: `Core/Debug/Panic.cs`, `ElfSymbolTable.cs`, `Hal/Common/Dwarf/`, and `IHalTrap.Backtrace`; checked by `TrapTests`, `PanicTests` and the new `tests/Host`. riscv64 done in M0-RV (#7): it walks frame records from s0, like arm64.
- **Exit:** on every active architecture the kernel prints the memory map and CPU features, then a deliberate page fault produces a readable panic with symbol names.

### M2: Memory management
- [x] Physical frame allocator from the Limine memory map: a bitmap with one bit per 4 KiB frame and a next-free hint, contiguous and aligned runs found by scanning; bootloader-reclaimable regions reclaimed. Done (#12): `Core/Mm/FrameAllocator.cs` and `PhysicalMemory.cs`, host-tested, with a frame-stress scenario on every architecture ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Memory#physical-memory)). The reclaim operation is built; boot calls it once the kernel runs on its own page tables (#13).
- [x] `IHalMmu` implementations: x86 4-level paging, arm64 VMSAv8 (TTBR0 user / TTBR1 kernel), riscv64 Sv48 with Sv39 fallback. Large pages for the direct map. Switch from Limine's page tables to our own. Done (#13): one shared walker (`Hal/Common/Paging/`) with an entry format per architecture, host-tested; the kernel's own tables map the image with W^X and a no-execute direct map in 2 MiB and 1 GiB pages where they fit; bootloader memory is reclaimed after the switch; `map-stress` on every architecture ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Memory#page-tables)).
- [x] Cache modes per architecture (PAT / MAIR / Svpbmt), so device memory is uncached and the framebuffer write-combining. Done (#14): `PageFlags` cache modes in every format, the kernel programs PAT and MAIR itself, riscv64 uses Svpbmt only when the device tree reports it; the framebuffer is write-combining in the direct map and `KernelAddressSpace.MapDevice` maps registers as Device ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Memory#cache-modes)).
- [x] Kernel slab allocator for fixed-size kernel objects, plus a general kernel heap behind `RhpNewFast`/`RhpNewArray`; `Kernel.Free(obj)` for explicit release. Each class gets its own slab cache, keyed by its `MethodTable`, so freed memory is reused only for the same type; arrays use size-class caches. Objects over 2 KiB get their own pages in a kernel virtual range, each followed by an unmapped guard page. `new` never returns null: running out of memory panics. A failable path arrives with its first caller, quota checks in M7 (decided 2026-12-16): `new` cannot return null soundly, and a generic `TryAllocate<T>` needs the generic lookups M3 brings. The analyzer (`tools/Analyzers`) makes every allocating expression in the kernel a build error unless its method or type carries `[KernelAllocates]`. Done (#15): `Core/Mm/KernelHeap.cs` behind `RhpNewFast`, `RhpNewArrayFast` and `RhpNewPtrArrayFast`, `Kernel.Free`, and DK0001 in `tools/Analyzers` ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Memory#kernel-heap)).
- [x] Page ownership tracking: every physical page records its single owner; pages are zeroed on free; W^X enforced in `Map` for every mapping, kernel included. Done (#16): an owner per frame beside the frame bitmap (`Core/Mm/FrameOwner.cs`), free frames always zero, and `MapResult.WriteAndExecute` from every `Map` ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Memory#physical-memory)). W^X also holds across aliases: the direct map reaches the kernel image read-only (#112).
- **Exit:** a stress test allocates, maps and frees many frames and objects with no leaks on every active architecture; host tests cover the allocators and all three page-table formats.

### M3: Kernel runtime completeness
- [x] Runtime helpers: allocation, `RhpAssignRef`/`RhpCheckedAssignRef` (no-op barriers), array covariance checks (`RhpStelemRef`), casting helpers, interface dispatch, stack probes, static base/class-constructor helpers, `memset`/`memcpy`/`memmove`, and `RhpThrowEx` → panic. The exact list per architecture is in [wiki, Runtime helpers](https://github.com/bizzehdee/dotOS/wiki/Runtime-helpers#the-two-kinds-of-helpers). `__security_cookie` is set at boot from the best entropy source available, and generic virtual methods are not supported (§21, 2026-12-16). Done (#17): `Core/Rt` (casts, boxing, interface dispatch, GC static bases at start-up, strings, `throw` as a panic), `Hal/<Arch>/RuntimeStubs.S` (barriers, the dispatch stub), the class-constructor runner and delegates in the corlib, and `Core/Boot/StackCookie.cs`; stack probes and `memset`/`memcpy`/`memmove` need no helper, because RyuJIT probes inline and calls the corlib's `SpanHelpers` ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Runtime-helpers#the-two-kinds-of-helpers)).
- [x] Prefer compile-time preinitialized statics. Avoid static constructors in early boot code. No `[ThreadStatic]` in the kernel (the analyzer enforces this; `tp`/FS/`TPIDR_EL0` belong to user mode). No static constructor runs at run time in the kernel, and the analyzer also rejects generic virtual methods, variant type parameters and `catch` clauses (§21, 2026-12-16). Done (#18): DK0002–DK0005 in `tools/Analyzers`, and `StaticConstructorTests`, which fails if the kernel image keeps any static constructor for run time ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Kernel-coding-rules#statics)).
- **Exit:** kernel code can freely use classes, interfaces, generics over structs, `Span<T>` and `stackalloc` without link errors on every active architecture.

### M4: Interrupts and time
- [x] x64: parse the MADT, mask the legacy 8259 PIC, LAPIC (x2APIC when CPUID reports it, otherwise xAPIC) + IOAPIC, LAPIC timer calibrated against the HPET, then the ACPI PM timer, then the PIT (§17.1). The clock is the TSC when CPUID reports it invariant, otherwise the HPET main counter; with neither, the TSC with a boot warning (decided 2026-12-16). Tested on q35 with and without the HPET (`hpet=off`); q35 always has a PM timer, so the PIT path is host-tested only. Done (#19): ACPI tables in `Hal/Common/Acpi/`, the portable `IHalIrq`/`IHalTimer` layer with its dispatcher and tick, and on x64 the APICs, calibration and clock in `Hal/X64/`; a 10 ms tick and COM1's receive interrupt are checked by `InterruptTests` ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Interrupts-and-time#interrupts-clocks-and-timers)).
- [x] arm64: GICv2/v3 from ACPI MADT/GTDT or the DT, generic timer. Both platform descriptions are built now and both are tested: QEMU `virt` with ACPI and with `acpi=off`, and GICv2 under `gic-version=2` (decided 2026-12-16). Done (#20): the device tree kept across reclaim, `Arm64Irq` with `GicDistributor`, `GicV3` and `GicV2`, `Arm64Timer` on the virtual timer, and PL011 receive; `InterruptTests` covers GICv3 and GICv2 each from ACPI and from the device tree ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Interrupts-and-time#interrupts-clocks-and-timers)).
- [x] riscv64: PLIC, or AIA (APLIC + IMSIC) when the DT reports it, from the DT; Sstc timer when the DT reports it, otherwise the SBI timer. AIA is built now and tested under `virt,aia=aplic-imsic` (decided 2026-12-16). Done (#21): `RiscV64Irq` with `Plic`, `Aplic` (direct and MSI) and `Imsic`, `RiscV64Timer` on Sstc or SBI, and NS16550A receive; `InterruptTests` covers the PLIC, `aia=aplic`, `aia=aplic-imsic` and the SBI timer ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Interrupts-and-time#interrupts-clocks-and-timers)).
- [x] Trap stubs save the general registers **and the FP/SIMD state** where the C# compiler may use it (XMM on x64, Q registers on arm64, F registers on riscv64), and restore both when a trap returns to the code it interrupted: interrupts are the first traps that return. Done (#22): FXSAVE, then XSAVE once enabled, on x64; q0–q31, FPCR and FPSR on arm64; f0–f31 and fcsr on riscv64; a breakpoint resumed through a test hook proves the round trip (`TrapReturnTests`, [toolchain](https://github.com/bizzehdee/dotOS/wiki/Traps-and-panics#traps)).
- **Exit:** a periodic tick is logged on every active architecture, and a UART receive interrupt arrives through the platform's interrupt controller (temporary in-kernel test handler).

### M5: Threads, all CPUs and the fair scheduler
- [x] Kernel thread objects with their own kernel stack and FP/SIMD save area. Context switch per architecture. A kernel thread's FP/SIMD state lives on its own stack: preemption keeps the full state in the trap frame (as since M4), and a switch saves the ABI's callee-saved FP registers and control word; the separate per-thread area arrives with user threads in M6 (decided 2026-12-17). Every kernel stack has an unmapped guard and an overflow panics on every architecture (decided 2026-12-17). Done (#23): 16 KiB stacks in 32 KiB slots (`Core/Mm/KernelStacks`), the trap-entry guard check on arm64 and riscv64 and the double-fault report on x64, `IHalContext` (`Hal/<Arch>/Context.S`), `Core/Threading` with a one-CPU round-robin scheduler and tick preemption that #24 and #26 extend, and locks on the heap, frame allocator and kernel page tables ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Threads-and-processors#threads-and-context-switch)).
- [x] **Bring up every CPU** through Limine MP on every architecture: per-CPU data, IPIs, TLB shootdown (IPIs on x64, hardware broadcast on arm64, SBI remote fence or IPIs on riscv64). Done (#24): `IHalSmp` and `Core/Smp` (per-CPU blocks, AP start-up before bootloader memory is reclaimed, IPIs through the LAPIC ICR, GIC SGIs, the IMSIC or SBI), per-CPU set-up in every HAL contract, TLB shootdown by IPI on x64 and riscv64 (IPIs, not SBI RFENCE, which does not promise to wait) and by broadcast on arm64, and the scheduler, tick, log and panic made per-CPU; tested with 4 and 8 CPUs on every interrupt controller ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Threads-and-processors#multiprocessor-start-up)).
- [x] CPU topology discovery: SMT siblings, cores, caches, NUMA nodes, and hybrid core classes (CPUID on x64, through `ICpuVendor`, which arrives here as the first vendor-specific behaviour; ACPI PPTT or DT `cpu-map`/`capacity-dmips-mhz` on arm64; DT on riscv64). Done (#25): `CpuPlace` per CPU from `IHalCpu.DescribeThisCpu`, x64 leaves 0x1F/0x0B, 4 and 8000_001D through `IntelTopology` and `AmdTopology`, the PPTT and SRAT, the device tree's `cpu-map`, `numa-node-id` and `capacity-dmips-mhz`, and `Core/Smp/Topology` for the scheduler. Hybrid classes are host-tested only (QEMU emulates none); x64 hybrid capacity awaits HFI and ACPI arm64's awaits CPPC through AML (M10) ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Threads-and-processors#cpu-topology)).
- [x] **Fair scheduler** (§2, "Process and thread scheduling"): EEVDF-style weighted fair queueing, hierarchical fairness between domains and then threads, per-CPU run queues with work stealing and periodic load balancing, topology- and hybrid-aware placement, real-time/normal/idle classes, affinity, tickless operation, sleep/timers. A real-time thread carries its own budget and period, as a seL4 MCS scheduling context does, and waits for its next period when the budget runs out; M7's scheduling-context lending moves that object (decided 2026-12-17). Done (#26): the policy in `Core/Sched` (EEVDF per CPU, group shares by Linux's "smp" formula so that groups are equal whatever their thread counts, seL4-style real-time budgets, idle class, topology-aware placement, stealing and load balancing, affinity), host-tested on a model of 4 and 8 CPUs, and `Core/Threading/Scheduler` with per-CPU queues and locks, sleep, block and wake, and a tickless one-shot timer ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Scheduling#the-scheduler)).
- [x] Locking primitives (spinlocks with IRQ save/restore, ticket or MCS locks for fairness under contention) with correct acquire/release ordering for weakly ordered CPUs. Ticket locks now; MCS locks can replace them behind the same API if measurements show contention (decided 2026-12-17). Done (#27): `Interlocked` and `Volatile` in the corlib, `IHalCpu` interrupt save/restore, `LoadAcquire` and `SpinWaitHint`, the ticket `Core/Sync/SpinLock`, and analyzer DK0006; .NET 11's riscv64 JIT does not make a volatile read an acquire, so `LoadAcquire` adds the fence there ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Threads-and-processors#atomics-and-locks)). Several CPUs contending for one lock are tested with SMP (#24).
- **Exit:** on every active architecture with 4 and 8 virtual CPUs (QEMU `-smp 4`, `-smp 8,sockets=1,cores=4,threads=2`): CPU-bound kernel threads keep every CPU busy; two groups with equal weight get equal CPU time within 5 percentage points of each other regardless of how many threads each has; a latency-sensitive thread still wakes within 5 ms of its due time (99th percentile) while all CPUs are loaded. A host-side scheduler model checks fairness and starvation-freedom. The two numbers allow for QEMU's software emulation sharing the host with other test machines (decided 2026-12-17). **Met on 2026-12-17** (`SchedTests`, `SchedModelTests`): no CPU idle, equal groups within 0.2 percentage points, 99th-percentile lateness 0.05–0.21 ms on x64, arm64 and riscv64 with both CPU counts.

### M6: User mode and processes
- [x] Syscall entry and exit per architecture (x64 `syscall`/`sysret` with STAR/LSTAR/SFMASK and `swapgs`; arm64 `svc`/`eret`; riscv64 `ecall`/`sret`) into the portable dispatcher.
- [x] Address-space objects, user threads, user stacks, and the user TLS register (FS / `TPIDR_EL0` / `tp`) per thread.
- [x] ELF loader in the kernel for **Init only** (static PIE, including `PT_TLS`), read from `initrd.tar`. Later processes are loaded by the Process subsystem in user mode. Init is C# compiled by ILC against a first cut of the user runtime (`src/User/Runtime`: entry glue, syscall stubs, ILC's runtime helpers, ELF TLS; no heap until M8, so an allocation ends the process).
- [x] Page-fault handling for user faults: kill the process and report it to its supervisor. Until IPC (M7) the kernel is the supervisor: it logs a fault report, reclaims the process and keeps its exit record; the kernel keeps running even when Init dies (the reboot policy arrives with supervision in M9).
- [x] ASLR for user processes, checked copy-in/copy-out helpers for all user memory access (SMAP/PAN on), validation of every syscall argument, and a syscall fuzzer running in `build/test.sh` from here on (fixed seeds; a longer opt-in run with a random seed). Spectre v1 clamping of the syscall number and table indexes, kernel values cleared from registers on the return to user mode, and a boot log of the speculative mitigations the CPU lacks; KPTI and Spectre v2 controls are #113 (M15).
- **Exit:** `Init` runs in user mode on every active architecture, makes a `DebugPrint` syscall, and a deliberate crash in it doesn't take down the kernel. **Met on 2026-12-17** (`InitTests`): on x64, arm64 and riscv64, Init, C# loaded from the initrd at a random base, prints `hello from user mode` through `DebugPrint` and exits; with the `crash` argument it is killed for a read near null, the kernel reports it and keeps scheduling, and boot ends with success.

### M7: Capabilities and IPC (the heart of the kernel)
- [x] A per-process capability table of handles to kernel objects with rights: `Endpoint`, `Notification`, `MemoryObject`, `AddressSpace`, `Thread`, `Process`, `IrqHandler`, `IoPortRange` (x86 only), `MmioRegion`, `DmaRegion`.
- [x] Capability operations: duplicate with reduced rights, transfer over IPC, close, revoke. **Cascading revocation** of derived capabilities (the basis of device removal, §8.2): revoking a parent atomically revokes every capability derived from it in every domain.
- [x] IPC: `Call`, `Reply`, `ReplyRecv`, `Send`, `Recv` on endpoints. Messages carry up to 4 words in registers, plus a per-thread 4 KiB IPC buffer page for up to 128 more words and up to 4 capabilities per message (decided 2026-12-17).
- [x] Notifications: `Signal`/`Wait` on a bitmask word. IRQs are delivered as notifications, through an `IrqHandler` capability and `IrqBind`/`IrqAck`, implemented now and tested with the serial port's receive interrupt (decided 2026-12-17).
- [x] **Move-only memory objects** (P4): `MemoryObject` capabilities can't be duplicated; sending one over IPC unmaps it from the sender (TLB invalidation on all CPUs) before the receiver can map it; a memory object maps into at most one address space. Buffer-queue helpers in the SDK build on this.
- [x] **Quotas** (D18) per process: memory including kernel objects, threads, capabilities, IPC queue slots; CPU share in the scheduler. Hierarchical: a new process's quotas are carved out of its creator's and return when it dies, so the total never exceeds what Init was given (decided 2026-12-17). Since #257 a memory quota is a ceiling, and only its guarantee is set aside.
- [x] **Scheduling-context lending** on synchronous IPC: the client's scheduling context runs the server's handling of the call, so service time is charged to the caller. Done (#39): a server runs a `Call` on its caller's scheduling entity (weight, EEVDF state, real-time budget, process group) until it replies, passing it on through nested calls and giving it back when it waits to receive or exits; `Call` and `ReplyRecv` switch straight to a partner that has switched out, on the same CPU (`Core/Threading/Scheduler.Lending.cs`, [toolchain](https://github.com/bizzehdee/dotOS/wiki/Scheduling#lending-in-detail)).
- [x] `ProcessCreate`, `ThreadCreate` and `ThreadStart` for user code: a process with an empty address space and explicitly given capabilities, threads with an IPC buffer and an optional exception port (decided 2026-12-17). M8's Process subsystem builds on them; the kernel's ELF loader stays Init-only.
- [x] **Death handling** (P3): when a process dies, pending calls to it complete with `PeerDied`, in-flight transferred buffers return to their senders or are freed, and its supervisor is notified. Done (#40): a call ends with `PeerDied` when its server exits or drops its reply, or when the endpoint's last Receive capability goes; a killed process's threads leave every wait, and a killed caller's lent entity is recalled from its servers (decided 2026-12-18); queued memory objects stay with their senders; the supervisor notification is #115's ([toolchain](https://github.com/bizzehdee/dotOS/wiki/IPC#when-a-process-ends-in-the-middle-of-a-call)).
- [x] Primitives for API subsystems (see §2, "Application API layers"): `FutexWait`/`FutexWake`; `ThreadSuspend`/`ThreadGetState`/`ThreadSetState`; **exception ports** (faults delivered as IPC to a handler that can resume the thread with modified state); `MemObject` designed with a pager hook and the `MemClone` (eager copy or copy-on-touch, never shared) syscall number reserved. Done (#41): futexes with timeouts, counted suspension with register state (general registers, pc, sp, flags, TLS), exception ports bound to a thread or a process and answered by `ExceptionReply`; a test process catches its own null-pointer faults and resumes; `MemClone` and `PagerBind` stay reserved (decided 2026-12-18, [toolchain](https://github.com/bizzehdee/dotOS/wiki/Exceptions-and-faults#exception-ports-suspended-threads-and-futexes)).
- **Exit:** a ping-pong benchmark, a capability-transfer test and a revocation test pass on every active architecture; IPC round-trip times are recorded per architecture. A test process catches its own null-pointer fault through an exception port and resumes. Ownership tests: a second mapping of a memory object is refused, the sender loses access after a transfer, and a transferred page arrives intact while a freed one comes back zeroed. A quota test: a process allocating without limit is stopped and the rest of the system is unaffected.

### M8: User runtime, garbage collector and SDK
- [x] User system module: per-architecture syscall stubs, entry-point glue, threads with ELF TLS, and a page-level heap that grows via `MemoryObject` mapping.
- [x] **User-mode GC**, so drivers, subsystems and the GUI toolkit can be written in ordinary C#:
  - non-moving mark-sweep with size-class free lists (no compaction, so no pointer fix-ups);
  - precise heap scanning using the GCDesc that ILC emits in every MethodTable; conservative scanning of thread stacks and saved registers (per-architecture register sets);
  - stop-the-world **per process** only (pause that process's threads through a kernel `ThreadSuspend` call); other processes and drivers keep running;
  - no-op write barriers (not generational at first); no finalizers at first, `IDisposable` for kernel handles instead;
  - a later step can add generations or concurrent marking if pause times matter for the GUI.
- [x] A larger BCL subset in the user corlib: `List<T>`, `Dictionary<TKey,TValue>`, `StringBuilder`, string formatting, `Span`-based parsing, and simple delegates/lambdas.
- [x] **Memory-safety tooling** (P2): the `DotOS.Corlib.Safe` reference surface; per-project-kind build settings (safe-only for apps, drivers and subsystems); the unsafe analyzer and inventory; the signing tool, which signs only safe-built images.
- [x] IPC source generator: an interface marked `[IpcInterface]` generates a client proxy and a server dispatcher (see §8).
- [x] **Developer experience, first cut** (§16): the `DotOS.Sdk` MSBuild SDK, `dk-app`/`dk-library` templates, host implementations of the IPC layer for unit tests, and the `dk` tool (`dk image`, `dk run`).
- [x] Name subsystem: register and look up services by name, handing back endpoint capabilities. Done (#48): flat dotted names owned by the badge that registered them, lookups returning the registered capability narrowed to Send and Transfer; Init starts it with the user runtime's program loader from a read-only copy of the initrd, and stops it by closing its endpoint ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Name-service#details-and-the-loader-of-programs)).
- [x] **Native API subsystem** (`ApiNative`) and the first cut of the `DotOS.Api` client library; the subsystem ELF note in every executable; the Process subsystem hands app creation to the API subsystem the note names. Done (#49): every user image carries the `native` note; Init starts ApiNative and hands it the programs, ApiNative starts apps it names with their own endpoint and a Name identity Name minted; the Process subsystem's part waits for M9, so Init asks ApiNative directly ([toolchain](https://github.com/bizzehdee/dotOS/wiki/ApiNative-service#details)).
- **Exit:** `Init` starts `Name` and `ApiNative`; a sample app started through the Native API subsystem registers a service and calls it through the generated proxy. A GC stress test (millions of short-lived objects, linked structures, multiple threads) runs for 10 minutes with stable memory on every active architecture, and host tests cover the mark/sweep logic.

### M9: Driver model, Device subsystem, input and a text console
- [x] **Driver package format** (§8.1): `driver.manifest` + one `driver.elf` per architecture, generated from attributes; ABI version check. Done (#50): `DotOS.Drivers` attributes, `dk-manifest` reading them from the IL, a strict manifest parser, DK2001–DK2004, one signature over ELF and manifest, boot-start packages in the initrd as `drivers/<name>/`, driver ABI 1.0 ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Driver-SDK#driver-packages)).
- [x] **Device subsystem**: the device tree, driver matching against manifests (including the architecture), loading each driver **once** into its domain through the Process subsystem and reusing the running instance for further matching devices, granting per-device capabilities, the `IDriver` lifecycle (`Start`/`AddDevice`/`RemoveDevice`/`Stop`/`Suspend`), per-client sessions on each published device endpoint, crash restart, and `drv list/load/unload/reload`. In this milestone it loads drivers from the initrd only. Done (#51): signatures verified in user mode, nodes from a bus interface (a test bus until #52), `drv` as admin IPC methods ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Device-service#details)).
- [x] **Bus drivers** as ordinary drivers: **AcpiPlatform** (read-only capabilities for the ACPI tables; reports PCI host bridges via MCFG and fixed devices such as COM1, i8042 and the CMOS RTC) and **DtPlatform** (reports DT nodes by `compatible` string: PL011, PL031, NS16550A, PCIe host controllers, virtio-mmio). **PCI** enumerates ECAM and reports PCI functions as child devices. Done (#52): Device carves what they describe; the kernel copies the firmware tables; x86 fixed devices from the FADT until M10 ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Bus-drivers#details)).
- [x] `Sdk.Drivers`: `RegisterBlock`, `Irq` (wait/ack), `DmaBuffer` (physical address, sync), PCI config helper. Done (#53): over the trusted runtime's bounds-checked windows, with `DeviceGrant` for each device's DMA memory and MSIs and a `NotifyWait` timeout ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Driver-SDK#the-framework)).
- [x] Kernel side: MSI/MSI-X setup on behalf of drivers where the architecture supports it (preferred over INTx, §20), and a per-process I/O permission bitmap on x86 for port access. Done (#54), with the rest of the hardware calls: the hardware root and `HardwareCreate`, `MmioMap`, `IoPortGrant`, `DmaAlloc`, `DmaSync` and `MsiConfigure`; MSIs on the local APIC, GICv3 ITS, GICv2m and the riscv64 IMSIC; mappings and port grants that end with the capability they were made through ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Hardware-access-and-DMA#the-kernels-side)).
- [x] Drivers: Uart16550 and Pl011; CmosRtc, Pl031Rtc and GoldfishRtc (feed the Time subsystem; needed for FAT timestamps); BootFramebuffer; **Ps2** on x86 (i8042 self-test, both ports, keyboard scan-code set 2 with translation off, mouse with IntelliMouse wheel detection, IRQ 1 and IRQ 12).
- [x] Subsystems: **Process** (ELF loading, spawn/wait, exit codes, arguments), **Input** (keymap US + UK to start, modifiers and repeat, pointer acceleration, event subscriptions), **Time**, **Console**. Done (#56): Process starts every program after Name and itself; Input, Time and Console serve their clients, fed by test sources until #55's drivers ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Process-service#details)).
- [x] **Event-driven device tree** (§8.2): `DeviceAdded`/`DeviceRemoved`/`DeviceSurpriseRemoved` from bus drivers at any time, children removed before parents, per-device capability trees revoked on removal, `RemoveDevice(dev, surprise)` on the driver instance. Devices found at boot go through the same path.
- [x] **Supervision tree** (P3): Init supervises subsystems, Device supervises drivers, the Native API subsystem supervises apps; restart with back-off; client libraries reconnect through Name.
- [x] **Manifests and least privilege** (P1): every process starts with only the capabilities its manifest declares and policy allows.
- [x] **Log** (in memory) and **Config** (defaults only until storage exists) subsystems (§14); the trusted prompt in text mode through Console.
- [x] **Driver developer tooling** (§16): `dk-driver` and `dk-subsystem` templates, host implementations of `RegisterBlock`/`Irq`/`DmaBuffer`, a first simulated device (virtio-blk) for host tests, and the **Debug subsystem** (GDB remote protocol over virtio-serial) behind developer mode. Done (#61): the Debug subsystem inspects, stops and continues apps; breakpoints and stepping come later, and only the `debug` scenario starts it until Init has a steady state.
- [x] **A shell on the console, and an Init that stays up** (#149): Console types and prints on the kernel's serial port on every architecture; the shell has `devices`, `time` and `drv list|load|unload|reload|kill`; a normal boot ends at its prompt and Init restarts what dies.
- [x] **Two devices, one driver instance; two clients, one device** (#150): shown on every architecture with two virtio devices of one kind.
- **Exit:** on every architecture, a shell on the serial or framebuffer console lists the device tree with the driver bound to each node and shows the time. On x64 it also takes PS/2 keyboard input; after `kill` of the Ps2 driver, Device restarts it and the shell keeps working. With two virtio devices of the same kind attached, only one driver instance runs and serves both, and two clients use one device at the same time through separate sessions.

### M10: ACPI subsystem (AML interpreter)
- [x] **AML interpreter in safe C#** (§15): table loading (DSDT, SSDTs), the full ACPI namespace, method execution with all AML opcodes needed by real firmware (ACPI 6.x), mutexes and events, `_OSI` handling, timeouts on runaway methods. The AcpiPlatform bus driver from M9 becomes the ACPI subsystem's device-enumeration side. Done (#62): it gives ACPICA's own results on ACPICA's test suite, but for a short list of differences with their reasons; the enumeration itself is #65.
- [x] **Operation regions** through capabilities: SystemIO, SystemMemory (only ACPI-reserved, NVS and MMIO ranges, never RAM owned by a process, P4), PCI config space, EmbeddedController, SMBus/GPIO later. Done (#63): the kernel checks and does each access for the ACPI subsystem; EmbeddedController regions came with their driver (#64).
- [x] **Embedded Controller** driver (ACPI EC) inside the subsystem, with its query events (`_Qxx`). Done (#64): found by `_CRS` or the ECDT, reached through the kernel's checked accesses. Its interrupt, and the global lock that some controllers need, came with #66.
- [x] **Device enumeration from the namespace**: `_HID`/`_CID`/`_UID`, `_STA`, `_CRS` resources (I/O, memory, IRQs, GPIOs) reported to the Device subsystem as device nodes; `_PRT` interrupt routing for PCI INTx (MSI stays preferred); `_OSC` negotiation so the OS gets native control of PCIe hot-plug, ASPM and AER. Done (#65): the ACPI subsystem reports to Device itself, and the kernel shares level-triggered lines. GPIO pins are read and logged; giving them to drivers waits for a GPIO controller driver. Acting on what `_OSC` hands over comes later.
- [x] **Notifications and events:** SCI handling, GPEs, `Notify` delivery to the drivers of the affected devices; ACPI-based hot-plug (`_EJ0`, bus/device check notifications) and dock/undock feeding §8.2. Done (#66) on x64: the kernel gives the ACPI subsystem the SCI and no other interrupt, notifications go through Device, and the PCI driver gives a new card addresses. arm64's Generic Event Device comes with #69.
- [x] **Drivers on top:** AcpiButton (power, sleep, lid), AcpiBattery and AcpiAc (`_BIF`/`_BIX`/`_BST`, `_PSR`), AcpiThermal (thermal zones: `_TMP`, `_PSV`, `_CRT`, active cooling/fans), AcpiVideo backlight later. Done (#67): each reads its device through a handle that reaches nothing else, and publishes what it read; the shell's `power` shows it. Acting on it is the Power subsystem's (M11, M15). Tested on firmware tables made for the test, not on a real laptop.
- [x] `\_S5`, `\_S3` and other sleep-state objects evaluated for the Power subsystem (the orderly shutdown sequence itself arrives with storage in M11; a static `\_S5` table scan stays as a fallback when the ACPI subsystem isn't running). Done (#68): the values, `_PTS`, `_WAK` and `_SST` through `IAcpi`, for a badge that only the Power subsystem will hold. The scan is user-mode code without the interpreter.
- [x] On arm64 ACPI systems (servers, QEMU `virt` with ACPI) the same subsystem runs; on DT systems it isn't started. Done (#69): the driver AcpiEvents holds the interrupts of the Generic Event Device, which stands in for the SCI. The power button and firmware hot-plug work on QEMU; no arm64 server was tried.
- **Exit:** on QEMU q35 (x64) and QEMU `virt` with ACPI (arm64) the full namespace loads, devices are enumerated from it, the power button and a QEMU ACPI PCI hot-plug event are handled, and a battery that a firmware table added to QEMU describes is reported (QEMU 10.2.1 has no battery of its own; a real laptop's moved to M17 on 2026-12-24). The ACPI conformance tests from the ACPICA test suite's AML samples run on the host against the interpreter. Killing the ACPI subsystem restarts it without taking the system down; malformed AML can't crash anything but the ACPI subsystem.

### M11: Storage, FAT32 (full read/write) and loading drivers from disk
- [x] Block interface `IBlockDevice` and drivers: virtio-blk first (all architectures under QEMU), then NVMe and AHCI (real hardware). Done (#70): the three serve disks on all three architectures under QEMU; real controllers are M17's (#137). One request at a time per disk (per controller for NVMe), and only the Storage subsystem's role opens a disk.
- [x] **Storage subsystem**: GPT and MBR partition parsing, one block device per partition, and a write-back block cache with explicit `Flush`. Data moves between FileSystem, Storage and block drivers as transferred buffers (loans for reads), never shared mappings. Done (#71): `IStorage` lists volumes and opens them for the FileSystem's role alone; the cache keeps the order that `Barrier` asks for, and forgets no change that the disk has not confirmed. What was not flushed when a disk's driver dies is lost and logged.
- [x] **Storage hot-plug** (§8.2): PCIe native hot-plug in the PCI bus driver (presence detect, link state, attention button, slot power, hot-plug MSI; BARs from firmware-reserved bridge windows); AHCI port hot-plug, with the Ahci driver reporting disks as child devices; NVMe namespace attach/detach events; automatic partition rescans and volume mount/unmount; the orderly "safe removal" flow and surprise-removal handling in Storage and FileSystem. Done (#72): before a disk leaves in order, FileSystem writes its volumes out and unmounts them; the disk that the system runs from stays. Under QEMU; SATA disks and single namespaces only against simulated controllers (#137).
- [x] **IOMMU** (P1), before storage drivers do heavy DMA: drivers behind one `IIommu` interface (Intel VT-d and AMD-Vi, Arm SMMUv3, RISC-V IOMMU; QEMU offers `intel-iommu`, `amd-iommu`, `smmuv3` and `riscv-iommu-pci`). Each DMA-capable driver gets its own IOMMU domain covering only its `DmaRegion`s.
- [x] **Scoped filesystem access** (P1): apps get directory capabilities (their own data directory by default), never the whole volume. Done (#74); grants through a file dialog are #186, in M14.
- [x] **FileSystem subsystem (VFS)**: mount table, path resolution, file handles, a POSIX-like file API (`Open/Read/Write/Seek/Truncate/Stat/ReadDir/Mkdir/Rename/Unlink/Flush`), and matching filesystem drivers to volumes through `IFileSystemDriver`. Done (#75): volumes are mounted at `/Volumes/<name>`, and Device runs their drivers.
- [x] **Fat32 filesystem driver**, full design in §11. RamFs driver for the initrd. Done (#76): both work on all three architectures under QEMU, checked with dosfstools and mtools. A checker for damaged volumes, and exchanging files with Windows itself, are still to come.
- [x] Mount the system volume (the partition the system was started from) at `/`, and data disks in `/Volumes`; create the standard layout (`/System`, `/Apps`, `/Data`, `/Home`, §14.1). Done (#77).
- [x] **Crypto primitives** in the SDK (safe C#, constant-time where it matters): SHA-256, SHA-512, HMAC and ECDSA P-384 signature verification, checked against the published test vectors. They verify driver and package signatures in this milestone; the rest of the crypto library and TLS follow in M13 (§12). Done (#108); the P-384 part is from #51.
- [x] **Persistent Config and Log** (crash-safe A/B writes, log rotation, crash reports, hash-chained audit log) and the **Package subsystem** (`.dkpkg` install/update/uninstall with rollback, from local files and USB sticks); `dk deploy` into a running VM (§14, §16). Done (#78): details in `docs/toolchain.md`, "Log and Config", "Packages".
- [x] **Orderly shutdown and reboot** (§13), now that there's storage to protect: the Power subsystem (first version) decides, and Init stops apps → subsystems (FileSystem flushes, FAT clean bit set) → drivers quiesce → kernel powers off or resets through the HAL. The ACPI fixed-feature **power button** triggers an orderly shutdown on x64. Done (#79), also on arm64 with ACPI, and for a critical temperature.
- [x] **Drivers from disk**: after `/` is mounted, Device switches to `/System/Drivers` and loads all remaining drivers from there (the ELF for the running architecture). `drv install <path>` copies a package in and rescans; `drv reload <name>` swaps in a new version at runtime. `build.sh` puts each architecture's boot driver set in the initrd, from `BootStart` manifests. **Signature checking is mandatory**: unsigned or wrongly signed drivers are refused. Done (#80): details in [the wiki](https://github.com/bizzehdee/dotOS/wiki/Device-service#drivers-on-the-disk). `build.sh` builds the boot driver set, without a tool of its own.
- [x] **File commands in the shell** (#174): `ls`, `cat`, `cp`, `mv`, `rm`, `mkdir` and appending, everywhere on the system volume but in `/System` and `/Apps`, and on the volumes in `/Volumes`. Done: FileSystem enforces where. Each is a program of its own that reaches only what was typed (#228).
- **Exit:** on every architecture the initrd contains only Init, the boot subsystems and boot-start drivers, and the rest load from FAT32. Rebuilding a driver, copying it onto the disk and running `drv reload` takes effect without a reboot. The shell can `ls`, `cat`, `cp`, `mv`, `rm`, `mkdir` and append on a FAT32 disk. `fsck.fat -n` and Windows `chkdsk` report a clean volume after the random-operation stress test, and files written by Windows/Linux read back byte-identical (and the other way round). **Hot-plug:** a virtio-blk disk and an NVMe drive hot-added through QEMU (`device_add` on a `pcie-root-port`) are detected, partitioned volumes mount, and both orderly removal and surprise removal (`device_del`) leave the rest of the system running.

### M12: USB (xHCI, HID keyboard/mouse, mass storage)
- [x] **xHCI driver** (PCI, so it's the same driver on all three architectures): BIOS/OS ownership handoff (USBLEGSUP) so x86 firmware stops its legacy PS/2 emulation; controller reset; DCBAA, command ring, event ring and transfer rings in `DmaBuffer`s; MSI-X (or INTx where needed); port reset and speed detection (USB 2 and USB 3 ports).
- [x] **USB bus layer** (inside the xHCI bus driver, plus the UsbHub driver): device enumeration (address, descriptors, configuration), external and root hubs, hot-plug and unplug, and control/bulk/interrupt transfers. Each USB interface is reported to the Device subsystem as a child device, which **loads the class driver from disk** by matching USB class/subclass/protocol or vendor/product IDs. Done (#82), without isochronous transfers, other settings of an interface and streams, which no driver planned so far needs.
- [x] **UsbHid**: boot protocol for keyboards and mice first, then a full report-descriptor parser (wheel, extra buttons, gaming mice, combo receivers). Feeds the Input subsystem through the same interface as PS/2. Done (#83), without lights and media keys, which Input has no calls for yet.
- [x] **UsbStorage**: bulk-only transport + SCSI (INQUIRY, READ CAPACITY, READ(10)/WRITE(10)). Presents an `IBlockDevice`, so FAT32 on USB sticks works for free.
- **Exit:** on all three architectures, with `-device qemu-xhci -device usb-kbd -device usb-mouse -device usb-storage`, the keyboard and mouse work, a FAT32 USB stick can be hot-plugged, mounted, written and removed, and unplugging and replugging the keyboard recovers on its own. UsbHid and UsbStorage are loaded from `/System/Drivers` only when a matching device first appears.

### M13: Networking
- [x] **`INetDevice` driver interface** (§12): frame transmit/receive as batched buffer transfers (P4), MAC address, link-state events, optional checksum/segmentation offloads.
- [x] NIC drivers: **VirtioNet** (all architectures under QEMU), **E1000e** (QEMU `e1000e` and real Intel gigabit NICs), and **UsbNet** (USB CDC-ECM/NCM Ethernet adapters, hot-pluggable). Igc and R8169/R8125 are in M17 (#178), as QEMU has neither.
- [x] **Network subsystem**: Ethernet, ARP, IPv4, IPv6 (NDP, SLAAC), ICMP/ICMPv6, UDP, TCP (NewReno first, then CUBIC; SACK, window scaling, timestamps), loopback, DHCPv4 client (DHCPv6 later), routing table, multiple interfaces, interface hot-plug and link changes.
- [x] **DNS resolver** (stub resolver with cache) inside the Network subsystem; **SNTP** client in the Time subsystem.
- [x] **Sockets in the native API**: TCP/UDP socket objects in `DotOS.Api`, async-friendly; each socket is a capability.
- [x] **Network permissions and firewall** (P1): apps declare network access in their manifest (outbound, listening ports, local network only); the Network subsystem enforces it per app identity, and inbound connections are denied by default.
- [x] **Package repositories over HTTPS**: a signed index plus signed packages; `pkg update` for apps and drivers (§14.4). The system itself comes as a package of its own, from a file (#166).
- [x] **Crypto library** in the SDK, completing the M11 primitives (safe C#, constant-time where it matters): HKDF, AES-GCM, ChaCha20-Poly1305, X25519 and Ed25519 (signing and verification). **TLS 1.3** client library on top, for apps.
- **Exit:** on all three architectures under QEMU: DHCP configures IPv4 and SLAAC configures IPv6; the shell resolves names, pings, and fetches a file over HTTP and HTTPS (TLS 1.3); a TCP throughput test over virtio-net is recorded; unplugging and re-plugging a USB Ethernet adapter, or killing a NIC driver or the Network subsystem, drops and then restores connectivity without affecting other apps; an app without network permission can't open a socket. Packet-parsing code is fuzzed in CI.

### M14: GUI layer
- [x] **Display subsystem (compositor)**, design in §10: drives the framebuffer through the `IDisplayDevice` interface of the BootFramebuffer driver (mapped write-combining), double buffering, damage tracking, window stacking and focus, a software cursor, and input routing from the Input subsystem.
- [x] Window protocol over IPC: create/destroy/move/resize a window, a **swap chain** of 2–3 surface buffers per window passed by ownership transfer (`Present(buffer, damageRects)` gives a buffer to the compositor, which hands back a released one), and input events delivered to the focused window.
- [x] **Gui toolkit** (`src/User/Gui`): a 2D drawing library (fills, lines, rounded rectangles, alpha blending, image blits), fonts (PSF bitmap fonts first, then TrueType rasterization with greyscale anti-aliasing), widgets (Window, Button, Label, TextBox, List, Menu, ScrollView, FileDialog), simple layout (stack/grid), and theming.
- [x] Desktop shell: wallpaper, taskbar/launcher, window decorations (move, resize, minimize, close). Done (#97): Display draws the frames, `Desktop` is a program of its own; details in [the wiki](https://github.com/bizzehdee/dotOS/wiki/Desktop-service).
- [x] **Trusted prompt in the GUI** (drawn only by the Display subsystem, with a trusted indicator), the optional **screen lock**, and a package manager UI (§14). Done (#98): the prompt and the lock cover the whole screen, bar included; `Software` is a program of its own. Details in the wiki: [Screen lock](https://github.com/bizzehdee/dotOS/wiki/Screen-lock), [Software](https://github.com/bizzehdee/dotOS/wiki/Software-window).
- [x] **File dialog of the system** (#186, P1): a trusted process shows the files, and the app gets a capability to just the file or folder that the person picks. Done (#186): `Picker`, a subsystem of its own; details in the wiki: [Picker service](https://github.com/bizzehdee/dotOS/wiki/Picker-service).
- [x] **Permissions of apps** (#213, P1): one catalogue, one trusted service with the owner's decisions, and taking back at once (§14.1). Before the apps, so that they use it from the start. Done (#213): `Permissions`, a subsystem of its own; details in the wiki: [Permissions service](https://github.com/bizzehdee/dotOS/wiki/Permissions-service).
- [x] **Room for apps** (#215): every quota from measurements, `memory` in the shell to see them, and a test that wants 128 MiB free on 1 GiB with the desktop up. Done (#215); details in the wiki: [Process service](https://github.com/bizzehdee/dotOS/wiki/Process-service).
- [x] Apps: Terminal (the shell inside a window), File Manager (over FAT32), Text Editor, Settings (keymap, mouse speed, resolution where firmware offers modes). Done (#99), without a setting for the resolution; details in the wiki: [Terminal](https://github.com/bizzehdee/dotOS/wiki/Terminal), [Files](https://github.com/bizzehdee/dotOS/wiki/Files-window), [Text Editor](https://github.com/bizzehdee/dotOS/wiki/Text-editor), [Settings](https://github.com/bizzehdee/dotOS/wiki/Settings).
- [x] Performance: blits and blending with `Vector128`, which .NET accelerates with SSE on x64 and NEON on arm64 (riscv64 falls back to scalar code until .NET gains RVV support). Done (#100): blending is four to five times as fast, copies two to three times.
- **Exit:** boot to the desktop on all three architectures under QEMU, and on one real AMD and one real Intel machine. Drag windows with a USB or PS/2 mouse, type in the editor, and save a file to the FAT32 disk that Windows can open. **Chaos test passes:** while the desktop is in use, killing any single app, driver or subsystem (except Init) leaves the system running and the killed component recovers.

### M15: Power management, hardening and real hardware
- [x] Logical CPU hot-plug (§8.2): take CPUs offline and online at runtime (PSCI on arm64, SBI HSM on riscv64, INIT-SIPI/halt on x64), migrating threads and IRQ affinity. Done (#101): from the shell, for every CPU but the one that booted. That one takes all device interrupts, so none has to move.
- [x] **Power management of CPUs** (§13): deeper CPU idle states (MWAIT C-states, PSCI `CPU_SUSPEND`, SBI HSM suspend), CPU frequency control (Intel HWP, AMD CPPC where available without AML, arm64/riscv64 later via SCMI/CPPC), power policies (performance / balanced / power saver) in Settings. Done (#102), for idle states that keep a CPU's registers. Real CPUs are M17's.
- [x] **Devices save power while idle** (§13): USB autosuspend and NVMe APST. Done (#234), for USB disks on the controller's own ports. SATA link power management and PCIe ASPM are M17's, on real PCs.
- [x] **System suspend to RAM and resume** (§13): the Power subsystem's suspend sequence (apps → subsystems → drivers `Suspend`, then `Resume` in reverse order), secondary CPUs taken offline and brought back, and per architecture: on x64, ACPI S3 through the ACPI subsystem (`_PTS`, `\_S3`, `_WAK`) with the FACS waking vector pointing at a kernel trampoline that restores paging, CPU state, interrupt controllers and timers (s2idle where firmware prefers it); PSCI `SYSTEM_SUSPEND` on arm64; SBI system suspend on riscv64. Done (#109) on x64, the only machine of QEMU's that can: apps are not asked and notice nothing, drivers keep their sessions, and the screen is locked first. s2idle, arm64 and riscv64 are #237.
- [x] NUMA-aware memory placement and scheduling on multi-socket machines. Done (#103), from ACPI's tables: a process has a home node for its memory and its threads. Tested in QEMU, which has no difference in speed between nodes.
- [ ] IOMMU validated on real hardware for each architecture (the drivers arrived in M11).
- [x] Guard pages, stack canaries for kernel stacks, KASLR and signed return addresses on arm64 (PAC). Shadow stacks on x64 (#242) and the external review of the unsafe inventory (#243) are tasks of their own; the compiler has no BTI.
- [x] Speculative-execution mitigations beyond the syscall boundary: KPTI on CPUs Meltdown affects (with PCID/ASIDs), and Spectre v2 controls per architecture, applied per CPU and logged. Done (#113): x64 has both, arm64 the firmware's call, riscv64 has nothing to turn on. The mechanism is tested in QEMU and on an AMD CPU, PCIDs and Intel's controls are not. The other weaknesses are #241.
- [x] UEFI Secure Boot: signed Limine, a dotOS key for enrolment, and Limine verifying kernel and initrd hashes.
- [ ] First real riscv64 hardware bring-up (see §21 for the open choice of board). Real PCs and the first arm64 boards (Raspberry Pis) are M17's.
- **Exit:** the integration suite passes on the riscv64 board. CPUs can be taken offline and brought back online at runtime under load. A QEMU guest on every architecture suspends to RAM and resumes with apps, storage and networking still working, and NVMe/USB devices enter low-power states when idle under QEMU. (The real-laptop idle-power and suspend checks are M17's, where real PCs are brought up; decided 2026-12-19.)

### M16: Stretch goals
- Real-board drivers beyond the Raspberry Pis (M17 drives the Pi's SD host): SDHCI/eMMC (with card-detect hot-plug), board-specific clocks and resets, DT overlays.
- Memory hot-add/remove through virtio-mem; Thunderbolt/USB4 with user authorization of external PCIe devices (§8.2).
- virtio-gpu (and later real GPU modesetting) for resolution changes and hardware cursors.
- exFAT; audio (Intel HDA / virtio-sound); Wi-Fi (needs firmware blobs and a large 802.11 stack); DHCPv6; a TLS server library.
- Hibernation (suspend to disk).
- GC improvements: generations, concurrent marking, finalizers.
- **Later API subsystems** (not committed, but the architecture is built for them): a **POSIX subsystem** (C# server + a musl-based C library; needs `MemClone` copy-on-write and user-mode pagers implemented), then a **.NET CoreCLR subsystem** on top of it (a dotOS PAL target for the runtime) so stock .NET apps run.

### M17: Raspberry Pi and PC hardware
Real hardware: the Raspberry Pi 3B, 3B+, 3A+ and Zero 2 W (arm64), and generic UEFI PCs with AMD and Intel CPUs (x86_64), booting from and using USB and SATA drives. Builds on M9 (drivers), M11 (storage, FAT32, AHCI), M12 (the USB bus layer, UsbHid, UsbStorage) and M13 (the network stack). Decided 2026-12-19.
- [x] **Pi boot shim** (§3, "Raspberry Pi boot"; #128): loaded by the Pi firmware as `kernel8.img`, with the kernel in it and the initrd loaded beside it; hands the unchanged kernel the Limine boot protocol (memory map from the device tree, higher-half direct map and kernel mapping, framebuffer from the mailbox, device tree, secondary cores from their spin tables, EL2 to EL1).
- [x] **Pi boot medium** (#129): `build.sh` makes `out/pi-card.img` (MBR, one FAT32 partition) with the Pi firmware fetched from a pinned raspberrypi/firmware release (SHA-256 checked, licence copied, nothing committed), `config.txt`, the shim with the kernel in it, and the initrd. The system volume lives on a USB drive, which the card's command line names.
- [x] **BCM2837 in the arm64 HAL** (#130): the BCM2836 per-core local interrupt controller and the BCM2835 ARM interrupt controller from the device tree (device interrupts, IPIs through the local mailboxes, the generic timer through the local controller).
- [x] **Pi platform drivers** (#131): the PL011 console, the firmware framebuffer, restart and power off through the watchdog, GPIO; DtPlatform matches the BCM283x nodes and their interrupts. No drivers for the mailbox, which only the boot shim uses, and the mini-UART, to which nothing is connected.
- [x] **DWC2 USB host controller driver** (#132) under M12's USB bus layer, so the hub, keyboard, mouse and USB mass storage work on the Pis.
- [ ] **PC Ethernet**: **Igc** (Intel I225/I226 2.5 GbE) and **R8169/R8125** (Realtek, common on PCs) as `INetDevice` drivers (#178).
- [ ] (Later) **EHCI**, only if one of the PCs needs it: the USB 2 controller of PCs from before about 2012. Newer PCs, most arm64 machines and riscv64 boards route USB through xHCI. Moved from M12 (#85).
- [x] **microSD** (#133): the Pi's SD host controller as an `IBlockDevice`. No board has a pin for card detect, so the driver asks the card.
- [x] **Pi Ethernet** (#134): the LAN9514 (Pi 3B) and LAN7515 (Pi 3B+) USB Ethernet chips as `INetDevice` drivers.
- [x] **QEMU `raspi3b` in the test suite** (#135): the shim, the Broadcom interrupt controllers, the UART, the SD host and DWC2 tested automatically.
- [x] **PC hardware** (#136; the checks on real PCs are in #138): boot from a USB stick (UEFI, Limine, xHCI and UsbStorage) and from an internal SATA disk (AHCI), the image written raw to the disk; read and write further SATA disks (GPT or MBR, FAT32), including AHCI hot-plug on eSATA and hot-plug-capable ports. AHCI mode only; legacy IDE mode is not supported.
- [ ] **Real-PC power and suspend**: M15's deep idle, frequency scaling, device low-power states and suspend to RAM checked on a real laptop or desktop (moved from M15's exit), SATA link power management and PCIe ASPM written and tried there (#234), and a real laptop's battery, adapter, lid and thermal zones shown by the shell's `power` (moved from M10's exit).
- [ ] **Hardware checklist**: a written test procedure for each board and PC, run on the real hardware before the milestone closes, with the results recorded on the issues.
- **Exit:** on a Pi 3B, 3B+, 3A+ and Zero 2 W, the SD card boots the shim, kernel and initrd; the system runs from a USB drive (its volume mounted and its drivers loaded from it); the text console works on the UART and the HDMI framebuffer; a USB keyboard works; the microSD card can be read and written; Ethernet on the 3B and 3B+ gets an address by DHCP. On one AMD and one Intel PC the owner has (UEFI, SATA in AHCI mode, models recorded in §21 when tested), the system boots from a USB stick and from a SATA disk, and a second SATA disk can be read and written. On a real laptop or desktop, idle power draw drops measurably with M15's deep idle and frequency scaling enabled, and NVMe/USB devices enter low-power states when idle; one real laptop suspends to RAM and resumes with apps, storage and networking still working (moved from M15), and the shell's `power` shows its battery, adapter, lid and thermal zones (moved from M10). The QEMU `raspi3b` tests pass in every `build/test.sh`, and the hardware checklist passes on every board and PC.

### 6.1 Effort, schedule and critical path

**Assumptions:** one experienced developer, part-time at **10–15 hours a week (≈ 650 hours a year)**, the full scope above, all three architectures kept in step as the architecture policy requires. Estimates are hours of focused work including testing and debugging; they are rough, and the largest uncertainties are flagged. Recalibrate after M2 (see below).

| Milestone | Effort (hours) | Part-time duration | Main uncertainty |
|-----------|----------------|--------------------|------------------|
| M0 Toolchain spike | 80–150 | 1.5–3 months | ILC with a custom system module on .NET 11 |
| M0-RV RISC-V gate | 40–150 | 1–3 months | Community RISC-V NativeAOT maturity |
| M1 HAL + bring-up | 100–160 | 2–3 months | |
| M2 Memory management | 120–200 | 2–4 months | |
| M3 Kernel runtime | 40–80 | 1–1.5 months | |
| M4 Interrupts and time | 100–160 | 2–3 months | Three interrupt controllers |
| M5 All CPUs + fair scheduler | 200–320 | 4–6 months | **High**: SMP concurrency bugs, scheduler tuning |
| M6 User mode | 100–160 | 2–3 months | |
| M7 Capabilities and IPC | 220–350 | 4–6.5 months | Revocation, ownership transfer |
| M8 Runtime, GC, SDK, native API | 300–450 | 5.5–8.5 months | GC correctness |
| M9 Driver model, input, console, Config/Log, debug | 250–400 | 4.5–7.5 months | |
| M10 ACPI subsystem | 350–600 | 6.5–11 months | **High**: real-firmware AML quirks |
| M11 Storage, FAT32, IOMMU, hot-plug, packages | 400–650 | 7.5–12 months | IOMMU on three architectures |
| M12 USB | 300–450 | 5.5–8.5 months | xHCI quirks |
| M13 Networking + TLS | 400–650 | 7.5–12 months | TCP correctness and performance |
| M14 GUI, toolkit, apps | 450–750 | 8.5–14 months | **High**: toolkit scope creep |
| M15 Power, hardening, riscv64 board | 300–500 | 5.5–9 months | **High**: real-hardware debugging |
| M17 Raspberry Pi and PC hardware | 400–650 | 7.5–12 months | **High**: the boot shim and DWC2 on real boards; debugging without a debugger on the Pis |
| **Total** | **≈ 4,150–6,850** | **≈ 6.5–10.5 years** | |

**Staged releases** (cumulative, part-time):

| Release | After | Cumulative effort | Roughly | What you have |
|---------|-------|-------------------|---------|---------------|
| R1 "Kernel" | M7 | 1,000–1,730 h | 1.5–2.7 years | A multi-core capability microkernel running isolated user processes with IPC, on every active architecture |
| R2 "Text-mode OS" | M11 | 2,300–3,830 h | 3.5–6 years | Drivers from disk, ACPI, storage and FAT32, packages, shell; usable from a console |
| R3 "Desktop OS" | M14 | 3,450–5,680 h | 5.3–8.7 years | USB, networking, GUI and apps |
| R4 "1.0" | M17 | 4,150–6,850 h | 6.4–10.5 years | Power management, Secure Boot, and real hardware on all three architectures: the riscv64 board, the Raspberry Pis, and AMD/Intel PCs booting from USB and SATA (M16's stretch goals not counted) |

**Critical path** (each step needs the previous one): M0 toolchain → M2 memory → M3 runtime → M5 scheduler → M6 user mode → M7 IPC and capabilities → M8 runtime/GC/SDK → M9 driver model → M11 storage → M14 GUI. ACPI (M10), USB (M12) and networking (M13) branch off after M9: with more people they could run in parallel; for one person they are sequential, so their order is a priority choice, not a dependency.

**Scope levers** (contingency only: the decision is to keep the full scope, §21; these are how to get a usable system sooner if needed, with the trade-off):

| Lever | Saves (approx.) | Trade-off |
|-------|-----------------|-----------|
| Bring up arm64 and riscv64 after R2 instead of in step from M0 (keep them compiling and host-tested) | 15–25% of M0–M11 effort, ≈ 400–700 h before R2 | Higher risk that the HAL picks up x86 assumptions; porting work arrives later in one block |
| Move ACPI (M10) after the GUI, as originally recommended | Brings R2 forward by ≈ 6–11 months | No AML-based device enumeration, `_PRT`, battery or lid until later; QEMU and desktops mostly work without it |
| A smaller first GUI: bitmap fonts only, a minimal widget set, terminal and editor only | ≈ 150–300 h | Less polished desktop at R3 |
| Networking without TLS at first | ≈ 150–250 h | No HTTPS until TLS is added |
| QEMU-only device set first (virtio + USB), real-hardware drivers (AHCI, Intel/Realtek NICs, PS/2) later | ≈ 200–350 h before R3 | Real machines usable later |
| Reuse permissively licensed C# code where it fits the safe-C# rules (for example crypto primitives, a TrueType rasterizer) | Varies | License review; code must be adapted to the corlib subset |

A **minimum viable OS**, if you want the shortest path to something real: x64 only, QEMU only, M0–M9 + virtio-blk + FAT32 + drivers from disk + USB HID + a small GUI with a terminal and editor ≈ **2,000–3,000 hours, about 3–4.5 years part-time**. Every lever keeps the architecture intact, so dropped scope can return later without redesign.

**Recalibration:** log actual hours per milestone. After M2, divide actual by estimated hours for M0–M2 and scale every remaining estimate by that ratio; repeat after M5 and M7, where the large uncertainties sit. First-time OS projects usually run over estimate.

## 7. Syscall ABI sketch

Numbers, arguments and results are the same on every architecture; only the registers differ:

| | Instruction | Number | Arguments | Results |
|-|-------------|--------|-----------|---------|
| x86_64 | `syscall` | `rax` | `rdi, rsi, rdx, r10, r8, r9` | `rax` (status), `rdx` |
| arm64 | `svc #0` | `x8` | `x0`–`x5` | `x0` (status), `x1` |
| riscv64 | `ecall` | `a7` | `a0`–`a5` | `a0` (status), `a1` |

The kernel ABI is private: only the user runtime, system subsystems, drivers and API subsystems use it. Apps use their API subsystem's library (§2). The user runtime calls a small per-architecture stub. Around 35 calls:

| Group | Calls |
|-------|-------|
| Capabilities | `CapDuplicate`, `CapClose`, `CapRevoke`, `CapInfo` |
| IPC | `Call`, `Reply`, `ReplyRecv`, `Send`, `Recv`, `NotifySignal`, `NotifyWait` |
| Memory | `MemCreate`, `MemMap`, `MemUnmap`, `MemProtect` (W^X enforced). Memory objects move between processes only as move-only capabilities inside IPC messages (P4) |
| Threads/processes | `ProcessCreate`, `ThreadCreate`, `ThreadStart`, `ThreadSuspend`, `ThreadResume`, `ThreadGetState`, `ThreadSetState`, `ThreadExit`, `Yield`, `Sleep` |
| Synchronization | `FutexWait`, `FutexWake` |
| Faults | `ExceptionPortBind`, `ExceptionReply` (resume with possibly modified state) |
| Reserved for later API subsystems | `MemClone` (eager copy or copy-on-touch; never a shared mapping), `PagerBind` (user-mode pager for a memory object) |
| Hardware (rights-checked) | `HardwareCreate` (carves from the hardware root), `IrqBind`, `IrqAck`, `IoPortGrant` (x86 only), `MmioMap`, `DmaAlloc`, `DmaSync`, `MsiConfigure`, `FirmwareRegionAccess`, `MachineStop` |
| Debug | `DebugPrint`, `DebugBreak` |

The authoritative definitions live in `src/Abi`, shared by kernel and user images, so the numbers and struct layouts can't drift apart. **Syscall numbers are permanent:** once assigned, a number never changes and is never reused, and a new call takes the next number after the highest ever assigned (decided 2026-12-17, §21).

## 8. Driver model

### 8.0 Drivers are shared system services, loaded once

- **A driver is loaded and run once for the whole system.** It runs in its own **driver domain**: an isolated, user-mode protection domain (its own address space and threads, scheduled by the kernel) that holds only the hardware capabilities it was granted. A driver is never a library linked into applications, and never duplicated per process or per application.
- **One instance serves all of its devices.** If the machine has two NVMe controllers, the single Nvme driver instance drives both: the Device subsystem calls `AddDevice` on the running instance for each matching device. (A manifest can opt into `instances = per-device` for drivers where isolating devices from each other matters more than memory; the default is one instance.)
- **Everyone reaches it over IPC.** The driver exposes its device interface (`IBlockDevice`, `IInputSource`, …) as an IPC endpoint for each device it drives. Many clients use the same instance at once; each client gets its own session (a handle with its own state and rights), and the driver multiplexes requests from all sessions onto the hardware.
- **Normally the clients are subsystems, not apps.** Apps talk to Storage, FileSystem, Input or Display through their API subsystem; those subsystems are the clients of the drivers. So a disk is driven by one driver instance, shared through one Storage subsystem, by every app on the system.
- **Separate domains per driver.** Two different drivers never share a domain, so one driver's crash or bug can't touch another's state (P3). When a driver crashes, only its devices go offline until the Device subsystem restarts it; clients see `PeerDied` on their sessions and reconnect.

```
 App A ─┐                                      ┌─ Nvme driver (one instance) ──▶ NVMe controller 0
 App B ─┼─ API subsystem ─▶ FileSystem ─▶ Storage ─┤                              ──▶ NVMe controller 1
 App C ─┘   (IPC)            (IPC)        (IPC)  └─ UsbStorage driver (one instance) ──▶ USB sticks…
```

```csharp
[Driver("virtio-blk")]
[MatchPci(Vendor = 0x1AF4, Device = 0x1042)]
public sealed class VirtioBlkDriver : IDriver
{
    // Called once per matching device on the single running instance.
    public Status AddDevice(DeviceContext dev)    // dev has Bar(n) → RegisterBlock, Irq, DmaAlloc, PciConfig
    {
        /* negotiate features, set up virtqueues in DmaBuffers, bind MSI-X → Irq */
        dev.Publish<IBlockDevice>(new VirtioBlkDevice(dev));   // one IPC endpoint per device, many client sessions
        return Status.Ok;
    }

    public Status RemoveDevice(DeviceContext dev) { /* quiesce, drain sessions, release */ return Status.Ok; }
}

sealed class VirtioBlkDevice : IBlockDevice      // serves every client session for this one device
{
    public Status GetGeometry(out ulong blocks, out uint blockBytes, out uint maxBlocks, out bool isReadOnly) { ... }
    public Status Read(ulong block, uint count, MemoryObject buffer, out MemoryObject filled) { ... }
    public Status Write(ulong block, uint count, MemoryObject buffer, out MemoryObject returned) { ... }
    public Status Flush() { ... }
}

[IpcInterface(Protocol = 0x0014)]
public interface IBlockDevice
{
    [IpcMethod(1)] Status GetGeometry(out ulong blocks, out uint blockBytes, out uint maxBlocks, out bool isReadOnly);
    [IpcMethod(2)] Status Read(ulong block, uint count, MemoryObject buffer, out MemoryObject filled);
    [IpcMethod(3)] Status Write(ulong block, uint count, MemoryObject buffer, out MemoryObject returned);
    [IpcMethod(4)] Status Flush();
    [IpcMethod(5)] Status Barrier();        // order without waiting (#71)
}
```

- The **source generator** produces the driver manifest from the attributes, plus an IPC client proxy and server dispatcher for each `[IpcInterface]`. There is no reflection anywhere, which suits NativeAOT.
- **Control path:** synchronous IPC. **Data path:** buffer queues that pass page ownership (`PageBuffer` is a move-only wrapper around a `MemoryObject` capability; a read is a buffer loan the driver fills and returns), with notifications as doorbells. Nothing is shared (P4).
- A driver can touch hardware **only through capabilities** that the Device subsystem handed it: an `MmioRegion` for a BAR or DT `reg` range, an `IoPortRange` (x86), an `IrqHandler`, a `DeviceGrant` (its DMA memory and MSIs; #53, the type reserved as `DmaRegion`).
- **Supervision:** the Device subsystem watches each driver domain. On exit or crash it revokes the driver's capabilities, resets its devices where possible, and restarts the single instance, re-adding every device it had (with back-off, and disabling it after repeated crashes). Client sessions end with `PeerDied` and reconnect through the Name subsystem.
- **Driver kinds:** *bus drivers* (`IBusDriver`) report child devices; *device drivers* implement a subsystem's device interface (`IBlockDevice`, `IInputSource`, `IDisplayDevice`, `IClock`, …); *filesystem drivers* (`IFileSystemDriver`) are matched against volumes, which the FileSystem subsystem reports to Device, rather than against hardware.
- C# 15 union types and closed hierarchies are a good fit for IPC message and status types.

### 8.1 Loading drivers from disk

**Package layout** (one folder per driver on the system volume):
```
/System/Drivers/VirtioBlk/
    x64/000001.tar      the NativeAOT static-PIE ELF, its manifest (simple key/value text generated from the attributes) and its signature
    arm64/000001.tar    one per architecture, built from the same C# sources; a later version has a higher number (#80)
    riscv64/000001.tar
```
```ini
name        = virtio-blk
version     = 1.2.0
abi         = 1                       ; driver ABI version; Device refuses mismatches
kind        = device                  ; bus | device | filesystem
arch        = x64, arm64, riscv64     ; architectures this package contains
interfaces  = IBlockDevice
boot_start  = true                    ; copied into each architecture's initrd by build.sh
match       = pci:1af4:1042           ; also pci-class:01:08:02, usb-class:03:01:01, usb:046d:c52b,
                                      ;      acpi:PNP0303, dt:arm,pl011, dt:ns16550a, fs:fat32
capabilities= mmio, irq, dma          ; the most this driver may ever be granted
```

**Loading sequence** when a device node appears (from a bus driver) or a volume appears (from Storage):
1. Device (for volumes, on FileSystem's report) looks the match key up in its **driver index**, built by scanning the manifests in `/System/Drivers` (and in the initrd during early boot) and keeping only packages for the running architecture. The most specific match wins (vendor:device > class), and the newest version wins among equals.
2. **If that driver is already running, it is reused**: skip to step 4. Otherwise Device asks the Process subsystem to create the driver's domain from `<arch>/driver.elf`, once. The domain starts with **no hardware capabilities**.
3. The driver's `Start` runs once for the instance (global initialization).
4. Device grants the running instance exactly the resources of the new device node (its MMIO ranges, IRQ/MSI vectors, I/O ports on x86, a DMA quota), limited to what the manifest declares, and calls `AddDevice`.
5. The driver publishes the device's interface endpoint; Device registers it with the owning subsystem (Storage, Input, Display, Time …) and with Name, so any number of clients can open sessions to it.
6. **Device removal** (hot-unplug): `RemoveDevice` on the instance; when an instance has no devices left, Device stops it after an idle timeout.
7. **Unload/reload:** Device calls `RemoveDevice` for each device and `Stop` on the instance (it quiesces hardware and drains sessions), revokes its capabilities, then ends the domain. `reload` starts the new version once and re-adds the same devices; subsystems reconnect their client sessions transparently where the interface allows (for example Input simply sees a source disappear and reappear).

**Rules**
- Drivers are only loaded from `/System/Drivers` and the initrd, never from arbitrary paths. **Every driver must be signed** (ECDSA P-384 over each ELF and its manifest, in one record, as decided for #45 and #50) by the dotOS build key or a key the user explicitly enrolled; the build signs only images built under the safe-only rules (P2). Device refuses anything else.
- The driver ABI (`src/Abi` + `src/User/Interfaces`) is versioned; minor versions only add methods, so old drivers keep loading.
- **Each driver is loaded once** for the whole system and shared by all clients over IPC; never per application. **Each driver has its own domain**: hosting two different drivers in one domain would let one crash or corrupt the other (P3).

### 8.2 Hot-plug

**Principle:** any device whose bus and hardware support hot-plug can be added and removed while the system runs, without a reboot and without affecting unrelated devices. Hot-plug is the normal path, not a special case: devices present at boot are simply "added" early, through the same code.

**Which devices can hot-plug, and how dotOS detects it:**

| Bus / device | Detection | Handled by | Milestone |
|--------------|-----------|------------|-----------|
| USB (keyboards, mice, storage, hubs) | xHCI port status change events, hub status-change endpoint | xHCI and UsbHub bus drivers | M12 |
| PCIe native hot-plug (slots, U.2 NVMe bays, QEMU `pcie-root-port`) | PCIe Slot Capabilities: presence detect, data-link-layer state change, attention button, power control, hot-plug interrupt (MSI) | PCI bus driver (native hot-plug controller) | M11 |
| SATA / eSATA disks | AHCI port interrupts (PhyRdy / port connect change), SError | Ahci driver, acting as a bus driver for its ports | M11 |
| NVMe namespaces | Asynchronous Event "namespace attribute changed" | Nvme driver, acting as a bus driver for its namespaces | M11 |
| virtio devices (QEMU) | PCIe hot-plug of virtio-pci devices | PCI bus driver | M11 |
| Network interfaces (USB Ethernet, PCIe NICs) | USB or PCIe hot-plug; link up/down events | Bus drivers + Network subsystem | M13 |
| Partitions and volumes | Appear or disappear with their block device; partition table rescans | Storage → FileSystem | M11 |
| CPUs (logical online/offline) | Administrative request; PSCI `CPU_ON`/`CPU_OFF` (arm64), SBI HSM (riscv64), INIT-SIPI / halt (x64) | Kernel (scheduler, IRQ routing) | M15 |
| Memory hot-add/remove | virtio-mem (QEMU, no AML needed) | Kernel (frame allocator) + a VirtioMem driver | M16 |
| Thunderbolt / USB4 PCIe tunnels | USB4 router events, then PCIe hot-plug | USB4 driver + PCI bus driver, with user authorization (below) | M16 |
| ACPI-described hot-plug (`_EJ0`, bus/device check notifications, docks; ACPI CPU/memory hot-plug later) | SCI and `Notify` events, interpreted by the ACPI subsystem | ACPI subsystem → Device subsystem | M10 |

**Kernel responsibilities**
- **Device capability trees with cascading revocation.** Every hardware capability (MMIO region, IRQ/MSI vector, I/O ports, DMA region) granted for a device is derived from that device node's root capability. Removing the device revokes the root, which atomically revokes every derived capability in every domain: mappings are torn down, IRQs are unbound, pending waits complete with `DeviceRemoved`.
- **Safe DMA teardown.** On removal, the IOMMU domain entries for the device are revoked only after the device can no longer issue DMA (bus mastering disabled, or link down), and the DMA pages are zeroed before reuse (P4).
- **Interrupt resources** (MSI/MSI-X vectors, GIC/IMSIC/PLIC entries) are allocated and freed dynamically.
- **CPU online/offline** (M15): migrate threads and IRQ affinity off a CPU before it goes offline, and add it back to the scheduler when it comes online.
- **Memory hot-add/remove** (M16): the frame allocator accepts new ranges at runtime; removing memory migrates the pages in that range. Because the kernel owns every mapping and each page has one owner (P4), it can copy a page and remap its single owner transparently.

**Device subsystem responsibilities**
- An **event-driven device tree**: bus drivers report `DeviceAdded`, `DeviceRemoved` and `DeviceSurpriseRemoved` at any time. Children are removed before their parent (a USB hub's devices before the hub; a PCIe switch's devices before the switch).
- On add: match a driver, load it **only if it isn't already running** (§8.0), grant capabilities, call `AddDevice`.
- On removal: call `RemoveDevice(dev, surprise)` on the driver instance, revoke the device's capabilities, and unpublish its endpoint; client sessions fail with `DeviceRemoved`. An instance with no devices left is stopped after an idle timeout.
- **Orderly ("safe") removal** on request from the user or an app with the right capability: FileSystem flushes and unmounts → Storage releases the block device → the driver quiesces the device (`RemoveDevice`, not surprise) → the bus driver powers the slot or port down (PCIe slot power control, USB port disable) → the user is told the device can be removed.

**Driver requirements** (enforced by the SDK and by review)
- Every driver must handle `AddDevice`/`RemoveDevice` for any number of devices at any time, including **surprise removal**: outstanding requests are failed, not leaked, and no thread waits forever.
- After surprise removal, MMIO reads from a PCIe device return all-ones; `RegisterBlock` offers `IsGone` checks and the SDK treats a revoked MMIO capability as `DeviceRemoved` instead of a crash.
- Bus drivers re-scan on change events, and allocate resources for new devices: PCI BARs come from bridge windows that firmware reserved for hot-plug; rebalancing bridge windows is a later improvement.

**Subsystem behaviour**
- **Storage/FileSystem:** volumes appear and mount automatically according to policy; on surprise removal of a volume with unflushed data, writes in flight fail, the loss is reported to the user, and the FAT clean bit stays cleared so the next mount checks the volume.
- **Input:** sources come and go; keys held on a removed keyboard are released so no key stays "stuck".
- **Display:** the boot framebuffer can't be hot-plugged; monitor and GPU hot-plug arrive with native GPU drivers (stretch).

**Security of hot-plugged devices (P1)**
- A new device is **untrusted until a signed driver binds to it**; it gets no DMA until its IOMMU domain is set up.
- **External PCIe (Thunderbolt/USB4)** requires explicit user authorization before the device is enumerated and given DMA, and is refused entirely on machines without an IOMMU.
- USB devices are matched by class with policy: for example, a new keyboard works immediately, while automatic mounting of new storage follows the user's setting.

## 9. Input stack

```
 i8042 (x86) ──IRQ1/12──▶ Ps2 driver ──┐
                                       ├─ IInputSource ─▶ Input subsystem ─▶ subscribers (Display subsystem, Console)
 xHCI ─▶ UsbHub ─▶ UsbHid ─────────────┘                  (keymaps, repeat, pointer accel)
```
- **Both buses at once.** Any number of keyboards and mice can be attached; the Input subsystem merges them. arm64 and riscv64 machines have no i8042, so USB is their only keyboard/mouse path (plus virtio-input later).
- **PS/2 details:** controller self-test and port test, disable translation, set scan-code set 2, enable mouse data reporting, detect the IntelliMouse wheel (sample-rate sequence 200/100/80) and 5 buttons (200/200/80). Laptops often expose the internal keyboard and touchpad as i8042, so PS/2 still matters on x86.
- **USB and firmware emulation:** until the xHCI driver takes ownership, x86 firmware may emulate a PS/2 keyboard from a USB keyboard through SMM. The xHCI handoff stops that. The PS/2 driver must handle the controller disappearing or ports going silent once that happens.
- **HID:** start with the boot protocol (fixed 8-byte keyboard and 3/4-byte mouse reports), then parse report descriptors for full devices. Map HID usages and PS/2 scan codes to one internal `KeyCode` enum, so keymaps are written once.
- **Events:** `KeyDown/KeyUp(KeyCode, modifiers, char?)`, `PointerMove(dx, dy)` or absolute (`usb-tablet` in QEMU gives absolute coordinates, which make VM testing much easier), `Button(n, down)`, `Wheel(dx, dy)`.

## 10. GUI architecture

```
 App (Gui toolkit) ──draws into──▶ its own back buffer (BGRA32, owned by the app)
        │  Present(buffer, damage): buffer ownership moves to the compositor   ▲
        ▼                                                                      │ released buffer moves back
 Display subsystem ──composites damaged regions──▶ back buffer ──copy──▶ framebuffer (write-combining, owned by Display)
        ▲
 Input subsystem ──events──┘  (hit-testing, focus, cursor, drag/resize of decorations)
```
- **Framebuffer: GOP is gone after `ExitBootServices`, the framebuffer isn't.** GOP is a UEFI boot service, so its functions (`QueryMode`, `SetMode`, `Blt`) are unavailable once Limine exits boot services. The **linear framebuffer GOP configured stays valid**: same physical address, mode and pixel format, still scanned out by the display hardware, as long as nothing reprograms it. Limine records it (base, size, stride, pixel format) before exiting and passes it on, on every architecture. Consequences: the resolution is fixed at whatever was chosen before `ExitBootServices` (`limine.conf`); no mode changes, no hardware cursor, no vsync; a GOP mode with no linear framebuffer (`PixelBltOnly`, rare) can't be used, and Limine reports that as no framebuffer. Device-tree platforms may describe the same thing as a `simple-framebuffer` node.
- **BootFramebuffer driver:** handles both sources (the Limine-provided UEFI framebuffer and DT `simple-framebuffer`). It never calls firmware. It validates the region and **transfers** the framebuffer's `MmioRegion` capability to the Display subsystem (P4: one owner), keeping only metadata and control (blanking, future mode handling) through `IDisplayDevice`. Map it **write-combining** (PAT / MAIR Normal-NC / Svpbmt): an uncached framebuffer is 10–50× slower to write. QEMU arm64/riscv64 need `-device ramfb` or `-device bochs-display`/`virtio-gpu-pci` for the firmware to offer GOP. A VirtioGpu or native GPU driver (stretch) implements the same interface and adds mode setting.
- **Compositing:** keep a back buffer in normal RAM, composite only the damaged rectangles (window order, alpha only where needed), then copy the damaged regions to the framebuffer. The cursor is laid over each row on its way to the framebuffer, so nothing under it has to be saved and put back (#94).
- **Surfaces (swap chain, P4):** each window has 2–3 surface buffers. The app draws into one it owns, then `Present` transfers it, with damage rectangles, to the compositor; the app loses access at that moment. The compositor composites from it and transfers it back once a newer frame replaces it. Zero-copy, and an app and the compositor never have the same pages mapped at once, so a misbehaving app can't race the compositor or read another window.
- **Toolkit:** retained widget tree, invalidate-on-change, layout pass, paint pass into the window surface. Written in ordinary C# on the user runtime and its GC (M8). Keep the hot paint and blit paths allocation-free so GC pauses stay short.
- **Resolution:** GOP modes can only be changed before `ExitBootServices`, so Limine picks the mode (`limine.conf`). Runtime mode switching needs virtio-gpu or a native GPU driver (stretch).

## 11. FAT32 design (full read/write)

**Layers:** `IBlockDevice` → partition → block cache (Storage) → Fat32 driver → FileSystem subsystem (VFS).

**Read side**
- Parse and validate the BPB/EBPB (bytes per sector 512–4096, sectors per cluster, reserved sectors, number of FATs, FAT size, root cluster, FSInfo sector). Refuse FAT12/FAT16, or add them later.
- Follow cluster chains through a cached FAT. Directory iteration handles 8.3 entries, **LFN entries** (UTF-16, checksum-verified against the short name), deleted and volume-label entries, and the `.`/`..` entries.
- Case-insensitive lookup, using the NT case bits (lower-case base/extension flags) when there is no LFN.
- All on-disk structures are little-endian, which matches all three target architectures; still read them through explicit little-endian helpers (`BinaryPrimitives`), never by casting unaligned pointers (unaligned access can fault on some riscv64 cores).

**Write side**
- **Cluster allocation:** next-fit using the FSInfo hint, keeping chains contiguous where possible; free-cluster count maintained in FSInfo (treated as a hint and recomputed at mount if the volume was not cleanly unmounted).
- **Mirror** every FAT write to all FAT copies (normally two).
- **Create:** generate a unique 8.3 alias (`NAME~1.EXT` algorithm), write the LFN entries plus the short entry in one contiguous run of directory slots, extending the directory by a cluster if needed and zero-filling it.
- **Delete:** mark the entries `0xE5` and free the cluster chain. **Rename/move:** write the new entries first, then remove the old ones; for directories, also fix up `..`.
- **Truncate/extend:** shrink or grow chains, zero-fill newly allocated space that a read could expose, and update the size in the directory entry.
- **Timestamps:** creation (with 10 ms resolution), modification, and access date, taken from the Time subsystem.
- **Clean-shutdown bit:** clear the "clean" bit in FAT[1] before the first change (not at mount, so that reading writes nothing; #76) and set it again on unmount/flush, so other OSes run a check after a crash. A volume that was not clean when it was mounted stays marked.

**Crash tolerance (FAT has no journal, so ordering matters):**
1. Allocate: write the FAT entries first (marking clusters used, then linking them).
2. Write file data.
3. Update the directory entry (size, first cluster, timestamps) last.
4. On delete, clear the directory entry before freeing clusters.

The driver does this for many operations at once (#76): it keeps changes to directories and the FAT in memory and writes them as one group, in that order with a barrier between the steps, on a flush, when there are many, or after a second. A cluster that was freed is not used again before its group is written, and an entry with its long name stays within one sector.

The worst case after a crash is then lost (orphaned) clusters, which `fsck` reclaims, rather than cross-linked files. The write-back cache follows these write barriers, and flushes on `Flush`, unmount, shutdown, and after a configurable interval (default 5 s).

**Testing:** host-side unit tests run against image files made with `mkfs.fat` and by Windows. A random-operation stress test (create/write/rename/delete/truncate with a model filesystem to compare against) is followed by `fsck.fat -n`. Round-trip tests exchange files with Windows and Linux.

## 12. Networking

```
 App ──sockets (DotOS.Api)──▶ API subsystem ──▶ Network subsystem ──INetDevice──▶ NIC driver (one instance) ──▶ NIC
                                                    (TCP/IP, DNS, firewall)           VirtioNet · E1000e · Igc ·
                                                                                       R8169/R8125 · UsbNet
```
- **The TCP/IP stack is a user-mode subsystem in safe C#.** It parses untrusted data from the network, so keeping it out of the kernel and memory-safe matters more here than almost anywhere (P1, P2). A crash restarts the Network subsystem: open sockets fail with `PeerDied`, apps reconnect, and the rest of the system is unaffected (P3).
- **Protocols:** Ethernet, ARP, IPv4, IPv6 with NDP and SLAAC, ICMP/ICMPv6, UDP, TCP (NewReno, then CUBIC; SACK, window scaling, timestamps, keep-alive), loopback, DHCPv4 (DHCPv6 later), a routing table with multiple interfaces, and a caching stub DNS resolver. SNTP time sync lives in the Time subsystem.
- **Driver interface `INetDevice`:** transmit and receive queues of frames passed as **batched buffer transfers**: many frames per transfer to keep IPC and TLB costs low, never shared rings (P4). Link-up/down and MAC/MTU are reported as events; checksum offload and TCP segmentation offload are optional capabilities a driver can advertise.
- **Data path performance:** the main costs are IPC round trips and page-ownership transfers per batch. Mitigations: large batches, buffer recycling between the driver and the Network subsystem, interrupt coalescing in drivers, and large receive buffers. Throughput is measured from the first working version (M13 exit) and tracked in CI.
- **Sockets:** TCP and UDP socket objects in `DotOS.Api`, each one a capability held by the app. Bulk socket data moves as buffer transfers for large reads and writes and as kernel copies for small ones.
- **Permissions (P1):** an app's manifest declares the network access it needs (outbound connections, listening on specific ports, local network only). The Network subsystem enforces this per app identity; inbound connections are denied unless an app is allowed to listen. Raw sockets need a separate capability.
- **Hot-plug (§8.2):** NICs can appear and disappear (USB Ethernet adapters, PCIe hot-plug); interfaces are configured automatically when they appear and their routes removed when they go.
- **Crypto and TLS:** an SDK crypto library (SHA-2, HMAC, HKDF, AES-GCM, ChaCha20-Poly1305, X25519, Ed25519) in safe C#, constant-time where secrets are involved, plus a TLS 1.3 client library for apps. Driver and package signatures are ECDSA P-384 over SHA-384; what verifies them, and HMAC, arrives first, in M11.
- **Out of scope for now:** Wi-Fi (firmware blobs and a large 802.11 stack), VPNs, a TLS server library, network filesystems.

## 13. Power management

Power management is split between the kernel HAL (mechanisms) and a user-mode **Power subsystem** (policy). How far it can go on x86 is limited by the decision not to interpret ACPI AML (§21): many PC power features live in AML.

| Feature | x86_64 | arm64 | riscv64 | Milestone |
|---------|--------|-------|---------|-----------|
| **Orderly shutdown** | The ACPI `\_S5` method through the ACPI subsystem (M10), writing `SLP_TYP` to the FADT PM1 control registers; a static `\_S5` table scan is the fallback if the ACPI subsystem isn't running; if S5 fails, all CPUs are halted safely and the console asks the user to power off | PSCI `SYSTEM_OFF` | SBI SRST (shutdown) | M11 |
| **Reboot** | FADT reset register (no AML); fallback: keyboard controller pulse, then triple fault | PSCI `SYSTEM_RESET` | SBI SRST (reboot) | M11 |
| **Power button** | ACPI fixed-feature power button (PM1 event registers + SCI interrupt, no AML) → orderly shutdown | Board/DT GPIO key or PSCI-managed | DT GPIO key | M11 |
| **CPU idle** | `HLT`, then `MWAIT` C-state hints from CPUID leaf 5 (Intel and AMD) | `WFI`, PSCI `CPU_SUSPEND` with DT idle states | `WFI`, SBI HSM suspend | M5 (basic), M15 (deep) |
| **Tickless idle** | One-shot LAPIC/TSC-deadline timer | Generic timer | Sstc / SBI timer | M5 |
| **CPU frequency** | Intel HWP (MSRs, no AML); AMD CPPC through MSRs where the CPU supports it; otherwise firmware default | SCMI or DT OPP tables (later) | SBI/CPPC (later) | M15 |
| **Device runtime PM** | USB selective suspend, NVMe APST; SATA link power management (ALPM) and PCIe ASPM where firmware grants OS control | same, PCIe/USB/NVMe | same | M15 (USB, NVMe), M17 (SATA, ASPM) |
| **CPU online/offline** | See §8.2 | PSCI `CPU_ON/OFF` | SBI HSM | M15 |
| **Suspend to RAM / resume** | ACPI S3 through the ACPI subsystem (`_PTS`, `\_S3`, `_WAK`) plus kernel support: save CPU state, set the FACS firmware waking vector to a real-mode trampoline that restores paging and resumes; s2idle where firmware prefers it | PSCI `SYSTEM_SUSPEND` on DT boards | SBI system suspend | M15 |
| **Battery, AC, lid, ACPI thermal zones, fans** | AcpiBattery, AcpiAc, AcpiButton and AcpiThermal drivers on the ACPI subsystem | DT drivers per board | DT drivers per board | M10 (drivers), M15 (policy) |
| **Thermal protection** | Hardware/firmware throttling always active; CPU temperature readout via MSRs for display | DT thermal sensors (later) | DT (later) | M15 |

- **Power subsystem (policy):** coordinates shutdown and reboot (apps → subsystems → drivers → kernel), chooses the power profile (performance / balanced / power saver), sets CPU frequency and idle policy through capability-guarded kernel calls, and has drivers suspend their devices when the machine does (#109). When a device is idle its driver knows by itself (#234).
- **Shutdown sequence:** Power tells Init (decided 2026-12-27), which has the API subsystems close apps (with a timeout) → subsystems persist state (FileSystem flushes every volume and sets the FAT clean bit) → Device stops drivers in reverse dependency order (devices quiesced, DMA stopped) → the kernel stops the other CPUs and powers off through `IHalPlatform`. A hung component is killed after its timeout; shutdown never hangs (P3).
- **Drivers:** every driver implements `Suspend`/`Resume` for runtime power management; drivers that can't simply stay powered. This is also the basis of system suspend later.
- **Scheduler cooperation:** tickless idle, packing light work onto fewer cores in power-saver mode, and preferring efficiency cores on hybrid CPUs for background work (§2, "Process and thread scheduling").
- **ACPI subsystem (§15):** laptop-class power management on x86 (sleep, battery, lid, thermals) comes from the user-mode ACPI subsystem built in M10. It runs with capabilities only for the I/O ports, MMIO and PCI config space the ACPI tables declare, so firmware bugs and malformed AML are contained like any other component's.

## 14. System management: owner, configuration, logging, packages

### 14.1 Single-user model
- dotOS is **single-user**: one implicit owner, no user accounts or login. Security rests on **app identity** (each signed package has one) and **capabilities** (P1); the owner is whoever operates the machine.
- An optional **screen lock** (PIN or password, stored as an Argon2id hash) protects an unattended session; it is not an account system.
- **Trusted prompt for privileged actions.** Installing unsigned-by-dotOS packages or drivers, enrolling a developer or vendor key, granting an app an extra capability (for example network listening or a directory outside its own), changing system policy, and enabling developer mode all require the owner's confirmation through a prompt that **only the Display subsystem (or Console in text mode) can draw**. Apps can't draw over it or fake it; it carries a trusted indicator.
- **File layout on the system volume:** `/System` (kernel, drivers, system components; read-only to apps), `/Apps/<app-id>` (installed apps), `/Data/<app-id>` (each app's private data; its only default filesystem capability, to read, and to write with `data-write`, #227), `/Shared` (what apps have in common, #227), `/Home` (the owner's documents; apps reach it only through file-dialog grants), `/System/Logs`, `/System/Config`.

- **Permissions of apps in one place** (#213): one list of what an app can be allowed, one trusted service (`Permissions`) that has the owner's decisions and asks through the trusted prompt, and the kernel's revocation to take back at once. No app can reach that service, and when it does not answer an app gets nothing that the owner can refuse.

### 14.2 Config subsystem
- A typed key/value store. Each package ships a **schema** and defaults in its manifest; the owner's overrides are stored separately, so updates can change defaults without losing settings.
- **Scoped access:** a component holds a capability for its own section only; the Settings app gets broader rights by policy, and changes to system policy go through the trusted prompt.
- **Crash-safe writes on FAT32:** each section is stored as two copies (A/B) with a sequence number and checksum; a write goes to the older copy and is flushed, and readers take the newest valid copy. A power cut mid-write leaves the previous version intact.
- **Change notifications** to subscribed components, so settings take effect without restarts.

### 14.3 Log subsystem
- **Structured events** (time, component identity, level, message, fields) from every app, driver and subsystem, plus the kernel log ring. Kept in memory first (so logging works before storage exists, M9), then persisted to `/System/Logs` with rotation and a size cap (M11).
- **Each component writes only its own stream**; reading other components' logs needs a capability (Settings, the `dk logs` developer tool).
- **Crash reports:** when a component crashes, its supervisor has Log capture a report: fault details, registers, a backtrace symbolized with the package's DWARF symbols, and the component's recent log lines.
- **Security audit log:** capability grants, trusted-prompt questions and answers, driver loads and refusals, signature failures, package installs and removals, key enrolments. Append-only and **hash-chained**, so tampering is detectable.

### 14.4 Package subsystem
- **One package format** (`.dkpkg`) for apps, drivers, subsystems and system updates: a manifest, one ELF per architecture, resources, DWARF symbols (optional, separate), and an ECDSA P-384 signature over everything.
- **Atomic install/update:** verify signature, ABI version and architecture → unpack into a new version directory → switch the "current" pointer (an A/B pointer file, crash-safe like Config) → keep the previous version for **rollback**. A driver update hands over to the Device subsystem's `reload` (§8.1).
- **Uninstall** removes the app and, after asking, its `/Data/<app-id>` directory.
- **Sources:** local files and USB sticks from M11; signed HTTPS repositories (a signed index plus signed packages) after networking in M13.
- **System updates** (kernel, initrd, boot subsystems) install into a second slot on the ESP with its own Limine entry; the previous system stays selectable in the Limine menu. Done (#166), as a second directory; details in the wiki: [Package service](https://github.com/bizzehdee/dotOS/wiki/Package-service#the-system-and-the-one-before-it). Automatic rollback after a failed boot is a later improvement.
- **Trust:** packages signed by the dotOS key install directly; other publishers' keys must be enrolled by the owner through the trusted prompt.

## 15. ACPI subsystem (AML interpreter)

**Role.** On ACPI machines (x86 PCs, arm64 servers, QEMU with ACPI), most platform knowledge lives in AML bytecode in the DSDT/SSDTs: device lists and resources, interrupt routing, power buttons and lids, batteries, thermal zones, sleep states, hot-plug. The ACPI subsystem interprets it in **user mode, in safe C#**, and turns it into device nodes, events and services for the rest of the OS. The kernel still parses only the static tables it needs to boot (MADT, HPET, SPCR, and on arm64 GTDT).

**Interpreter**
- Loads the DSDT and SSDTs (including dynamically loaded tables via `Load`/`LoadTable`), builds the namespace, runs `_INI` methods in the required order, and executes methods with the full ACPI 6.x object model: integers, strings, buffers, packages, fields and buffer fields, mutexes with sync levels, events, references, implicit conversions.
- **Operation-region handlers** per address space: SystemIO, SystemMemory, PCI config, EmbeddedController, and later SMBus/GPIO/GenericSerialBus. `_REG` is called as handlers become available.
- **Robustness:** method execution has timeouts and recursion limits; malformed AML is rejected without crashing the subsystem; `_OSI` answers mirror what firmware expects from mainstream OSes, so firmware takes its well-tested paths.

**Security and containment (P1–P4)**
- The ACPI subsystem gets a read-only copy of the ACPI tables and one capability to ask the kernel for a checked access (`FirmwareRegions`, #63; decided 2026-12-22). It holds no ports and no MMIO, since firmware uses registers that drivers hold as well. **SystemMemory opregions are limited to ACPI-reserved, ACPI NVS and MMIO ranges, never RAM owned by a process** (P4); attempts outside are logged and refused.
- It's a restartable subsystem: a crash re-runs initialization and re-enumerates devices without taking down the system (P3).

**What it provides**
- **Device enumeration:** namespace devices with `_HID`/`_CID`/`_UID`, `_STA` and `_CRS` resources become device nodes in the Device subsystem (it replaces the static-table AcpiPlatform bus driver from M9).
- **Interrupt routing:** `_PRT` for PCI INTx (MSI/MSI-X remains preferred), `_PRS`/`_SRS` link devices.
- **Native control negotiation:** `_OSC` so dotOS owns PCIe hot-plug, ASPM, PME and AER.
- **Events:** the SCI interrupt, or on arm64 the Generic Event Device's; fixed events (power/sleep button), GPEs (`_Lxx`/`_Exx`), Embedded Controller queries (`_Qxx`), and `Notify` delivery to the drivers of the affected devices.
- **Hot-plug:** ACPI bus/device-check and eject (`_EJ0`) notifications, docks, feeding the device tree (§8.2).
- **Power:** sleep-state objects and methods (`\_S3`, `\_S5`, `_PTS`, `_WAK`) for the Power subsystem; device power states (`_PSx`, `_PRx`).
- **Drivers on top:** AcpiButton (power, sleep, lid), AcpiBattery and AcpiAc, AcpiThermal (thermal zones and fans), later AcpiVideo (backlight).

**Testing:** on the host, against AML compiled from ACPICA's test sources and DSDT/SSDT dumps from QEMU and real laptops and desktops (collected with `acpidump`); an AML fuzzer; in QEMU, power button, battery (`acpi-battery` where available), and ACPI PCI hot-plug.

## 16. Developer experience

- **`DotOS.Sdk`, an MSBuild SDK** (`<Project Sdk="DotOS.Sdk">`) that hides ILC, linker scripts, per-architecture builds, manifests and signing. The project kind is one property (`<DotOSKind>App | Driver | Subsystem | Library</DotOSKind>`), which also selects the safe-only corlib surface (P2). `dotnet build -p:DkArch=all` builds every architecture.
- **Project templates** (`dotnet new dk-app`, `dk-gui-app`, `dk-driver`, `dk-subsystem`, `dk-library`), each with a host-side test project.
- **`dk` command-line tool** (a .NET local tool, `dotnet dk`; grows out of `build.sh`/`run.sh`):
  - `dk image` builds a bootable multi-architecture disk image;
  - `dk run --arch arm64 --smp 8 --devices nvme,usb-kbd,e1000e` boots it in QEMU with the chosen devices, and `--disk FILE` keeps what the system writes (#199);
  - `dk deploy` pushes a package into a running VM (over virtio-serial, later the network) through the Package subsystem's developer mode;
  - `dk package` builds, signs and packs one app or driver (#198);
  - `dk debug` opens GDB on a running app (#197), or on one that it starts and stops before its first instruction (#204);
  - `dk symbolize`: names the method and line of each crash report in a file or on standard input (#206)
  - `dk logs` prints what a running machine logged, and what it logs from then on, over the debug line (#207);
  - `dk test` runs a project's own tests in a machine without a display and gives an exit code (#208);
  - to come: `dk sign` and `dk keys`.
- **Debugging**
  - Kernel: QEMU's gdbstub with `gdb-multiarch`, LLDB or VS Code, stepping through the C# source thanks to ILC's DWARF output.
  - Apps, drivers and subsystems: a **Debug subsystem** built on exception ports and the thread-state syscalls (M7) speaks the GDB remote protocol over virtio-serial or TCP, so a debugger can attach to one component while the rest of the system keeps running. Breakpoints are written into the debuggee's code through a capability-gated kernel call that preserves W^X and one-owner pages (the code page is modified by the kernel, never shared).
  - `dk package --configuration Debug` keeps an app's local variables (#200).
  - Debugging needs **developer mode**, which the owner enables through the trusted prompt; it's off by default (P1).
- **Host-side testing of drivers and subsystems:** the SDK interfaces (`RegisterBlock`, `Irq`, `DmaBuffer`, IPC proxies, `PageBuffer`) have host implementations, so drivers and subsystems run inside ordinary .NET unit tests against **simulated devices** (for example a virtio-blk or xHCI model). Fast feedback without booting QEMU; QEMU integration tests cover the rest.
- **Editor support:** VS Code is the main editor (the owner's choice, 2026-12-30). This repository (#190) and the project templates (#203) come with its tasks and launch configurations; what they do is in `dk` and the build scripts, so other editors work as well. One start debugs the kernel (#192), an app (#204), a driver from its own project, or any driver, service or subsystem of the repository (#205) from its C# source. The analyzers report unsafe-code, allocation and API rules as you type. Also to come: other development machines than Linux (#209), the extension on the stores (#210), and the packages from nuget.org, GitHub Packages or a local folder (#211).
- **Profiling and tracing:** a sampling profiler (timer-interrupt sampling of a chosen process, symbolized), IPC call tracing with timings, scheduler traces; CPU performance counters later.
- **Documentation:** a docs site generated from XML doc comments (DocFX), plus guides (architecture, writing an app, writing a driver, defining IPC interfaces, porting the HAL) and a `samples/` folder that CI builds.

## 17. Platform support per architecture

### 17.1 x86_64: AMD and Intel

Almost everything the kernel uses is architectural and identical on both vendors. These are the differences to handle:

| Area | AMD | Intel | Approach |
|------|-----|-------|----------|
| Feature detection | CPUID `0x8000_00xx` leaves (topology in `0x8000_001E`) | CPUID leaves `0xB`/`0x1F` for topology | Generic CPUID layer + `ICpuVendor` for topology. M1 detects the vendor; `ICpuVendor` arrives with topology in M5. |
| `SYSRET` | Safe with a non-canonical RCX | **#GP in ring 0** if RCX is non-canonical (CVE-2012-0217) | Check that the user RIP is canonical before `sysret`; otherwise return via `iretq`. Do it on both vendors. |
| IOMMU | AMD-Vi (ACPI `IVRS` table) | VT-d (ACPI `DMAR` table) | Two drivers behind `IIommu` (M11). |
| x2APIC | Supported on Zen and later | Supported widely | Use x2APIC when CPUID reports it, otherwise xAPIC MMIO. |
| Timers | Invariant TSC on modern parts; HPET sometimes absent | Invariant TSC; HPET usually present | Calibrate against HPET, fall back to the ACPI PM timer, then PIT. The clock is the invariant TSC, otherwise the HPET main counter, otherwise the TSC with a warning (M4). |
| Errata / speculation | Spectre-style mitigations (IBPB, retpoline-equivalents) | Same plus Meltdown on older parts (would need KPTI) | Read `IA32_ARCH_CAPABILITIES`; KPTI only if Meltdown-vulnerable (#113). Logged at boot. |
| Microcode | — | — | Rely on firmware-loaded microcode. |

**Test matrix:** QEMU TCG with `-cpu EPYC-v4` and `-cpu Skylake-Client-v4` (or newer models) in CI, so both vendor paths run on every change. Real hardware: at least one AMD (Zen 2+) and one Intel (8th gen+) machine, booted from a FAT32 USB stick.

### 17.2 arm64

- **Baseline:** ARMv8.0-A (the .NET 11 minimum). Use LSE atomics, PAN and other v8.1+ features only when ID registers report them.
- **Two platform styles:** ACPI + SBSA-style servers and QEMU `virt` with edk2 (GICv3, PCIe ECAM, PL011, generic timer), and DT-described boards. Start with QEMU `virt` in ACPI mode, then DT mode, so both platform drivers get exercised. The first real boards (M17) are the Raspberry Pi 3 and Zero 2 W: Cortex-A53 cores, the Broadcom interrupt controllers rather than a GIC (the GIC-400 arrived with the Pi 4), a DesignWare DWC2 USB controller rather than xHCI, no PCIe, and boot through dotOS's shim rather than UEFI.
- **Firmware:** PSCI for CPU start (Limine uses it), power-off and reset.
- **Caches and DMA:** QEMU `virt` and servers are coherent; boards may not be, so drivers must use `DmaBuffer.SyncForDevice/SyncForCpu`.
- **Out of scope:** Apple Silicon (no UEFI, custom interrupt controller), arm32.

### 17.3 riscv64

- **Baseline:** RV64GC with Sv39 at minimum (Sv48 preferred), matching the RVA22-style profile modern boards and QEMU implement. Use Sstc, Svpbmt, Zicbom (cache management) and AIA only when the device tree reports them.
- **Firmware:** OpenSBI in M-mode; the kernel runs in S-mode and calls SBI for timers (unless Sstc), IPIs, remote fences, reset and the debug console. UEFI comes from edk2 (QEMU) or U-Boot's UEFI layer (boards).
- **Interrupts:** PLIC on most current hardware; AIA (APLIC + IMSIC) where present, which is also what enables MSI. Without AIA, PCI devices use INTx through the PLIC, and the routing comes from the device tree's `interrupt-map`, so no AML is needed.
- **.NET status:** RISC-V is **not an officially supported NativeAOT target**; it relies on community work in `dotnet/runtime`. Hence the M0-RV gate.
- **Real hardware:** a UEFI-capable board (open choice, §21).

## 18. Testing and debugging

- **Host unit tests** (`tests/Host`, xUnit on normal .NET 11) cover the dual-compiled pure logic: allocators, all three page-table builders, ELF/FDT/ACPI parsers, capability table and revocation, IPC codecs, the GC, FAT32, and the scheduler model.
- **Integration tests** (`tests/Integration`): a harness boots QEMU headless per architecture with a test-mode initrd. Tests report over serial, and the guest exits with a status code: `isa-debug-exit` on x64, semihosting `SYS_EXIT` (`-semihosting`) on arm64, semihosting `SYS_EXIT` on riscv64 too (decided in M0-RV over the `virt` machine's sifive_test device, which would need an MMIO mapping before any C# runs). CI runs on every change for x64 (AMD and Intel CPU models), arm64 and riscv64.
- **QEMU command lines** (`run.sh`):
  - x64: `qemu-system-x86_64 -machine q35 -cpu max -m 1G -drive if=pflash,format=raw,readonly=on,file=OVMF_CODE.fd -drive if=pflash,format=raw,file=<per-run copy of OVMF_VARS.fd> -drive format=raw,file=out/disk.img,snapshot=on -serial stdio -display none -no-reboot -device isa-debug-exit,iobase=0xf4,iosize=0x04`
  - arm64: `qemu-system-aarch64 -machine virt,gic-version=3 -cpu cortex-a72 -m 1G -drive if=pflash,format=raw,readonly=on,file=edk2-aarch64-code.fd -drive if=pflash,format=raw,file=<per-run copy of the vars store> -drive format=raw,file=out/disk.img,snapshot=on -device ramfb -serial stdio -display none -no-reboot -semihosting` (cortex-a72 matches ILC's ARMv8.0-A baseline; Ubuntu's edk2 build faults under `-cpu max`, see [the wiki](https://github.com/bizzehdee/dotOS/wiki/Build-scripts#running-under-qemu))
  - riscv64: `qemu-system-riscv64 -machine virt,acpi=off -cpu rv64 -m 1G -bios default -drive if=pflash,format=raw,readonly=on,file=RISCV_VIRT_CODE.fd -drive if=pflash,format=raw,file=<per-run copy of RISCV_VIRT_VARS.fd> -drive format=raw,file=out/disk.img,snapshot=on -device ramfb -serial stdio -display none -no-reboot -semihosting` (`acpi=off` because, with ACPI tables, Ubuntu's edk2 gives the boot loader no device tree, which riscv64 reads its ISA from; see [the wiki](https://github.com/bizzehdee/dotOS/wiki/Build-scripts#running-under-qemu))
- **Device coverage in QEMU** (all architectures unless noted): `-device qemu-xhci -device usb-kbd -device usb-mouse -device usb-tablet -device usb-storage,drive=stick`, `-device virtio-blk-pci`, `-device nvme`, `-device ahci` + `ide-hd`; the i8042 is present on q35 only. Input can be scripted through the QEMU monitor (`sendkey`, `mouse_move`, `mouse_button`) or QMP `input-send-event`.
- **GUI tests:** screenshots via the QEMU monitor `screendump`, compared against reference images with a tolerance.
- **Panics:** register dump, then a backtrace symbolized from the kernel ELF's symbol table. arm64 (and riscv64) walk frame pointers. x64 unwinds with DWARF CFI from the kernel's `.eh_frame`: RyuJIT sets up `%rbp` in only about a quarter of x64 functions, and ILC 11.0.0 ignores `--codegenopt JitFramed=1`, so a frame-pointer walk would skip callers (decided 2026-12-16).
- **Security and robustness tests** (CI, all architectures):
  - **chaos test:** kill random apps, drivers and subsystems during workloads (file copy, GUI use, USB hot-plug); the system must keep running and the killed components recover (P3);
  - **scheduler tests:** fairness between groups with different thread counts, starvation-freedom, wake-up latency under full load, load balancing across 4–16 virtual CPUs with SMT and hybrid topologies (QEMU `-smp` with sockets/cores/threads), and IPC time charged to the caller;
  - **network tests:** DHCP/SLAAC, DNS, TCP/UDP correctness against a host-side peer, throughput tracked over time, packet-parser fuzzing, NIC and Network-subsystem kill/restart;
  - **power tests:** orderly shutdown and reboot from the power button (QMP `system_powerdown`) on every architecture, with volumes left clean;
  - **hot-plug tests:** scripted through QMP: `device_add`/`device_del` of USB devices, virtio-blk, NVMe and virtio-net on `pcie-root-port`s (with `hotplug=on`), AHCI disk attach/detach, CPU offline/online, and virtio-mem resizing later; repeated hot-plug storms during I/O must leak no memory, capabilities or IRQ vectors, and surprise removal mid-transfer must fail requests cleanly (P3);
  - **syscall and IPC fuzzing** of the kernel and of each subsystem's IPC interface with random and malformed messages; any kernel crash or subsystem hang is a failure;
  - **ownership tests:** attempts to map a page twice, use a buffer after transferring it, or read recycled memory must all fail or return zeroes (P4);
  - **quota tests:** runaway allocation, thread creation and IPC flooding are stopped without affecting other processes;
  - **build checks:** the unsafe inventory matches the reviewed baseline, and every shipped image is signed.
- **Low-level debugging:** QEMU `-d int -no-reboot`, the QEMU gdbstub bound to loopback (`-S -gdb tcp:127.0.0.1:<port>`, not `-s`, which listens on every interface) with `gdb-multiarch` and full DWARF source debugging of the C# code, and the QEMU monitor for `info tlb`, `info registers` and `info mem`.

## 19. Prior art worth reading

- **zerosharp** and **bflat** (Michal Strehovský): NativeAOT with no runtime, a custom system module, bare-metal targets. Closest to M0.
- **MOOS**: a C# OS on NativeAOT for x64. Useful reference for runtime helpers, interrupts and a basic GC.
- **Cosmos**: a C# OS using its own IL2CPU compiler rather than NativeAOT. Different approach, but useful for drivers.
- **seL4**: IPC and capability design, and a microkernel that supports x86_64, arm64 and riscv64 from one code base; a good model for the HAL split.
- **Fuchsia Zircon**: handles, rights, user-mode driver hosting, also multi-architecture (x86_64, arm64, riscv64).
- **Limine**: the boot protocol specification.
- **Singularity / Midori** (Microsoft Research): managed-code OS design.

## 20. Risks and gotchas

| Risk | Mitigation |
|------|------------|
| **RISC-V NativeAOT is community-supported only**; ILC for riscv64 must be built from source and may have codegen gaps. | M0-RV gate; pin the commit; keep riscv64 in CI once it passes; defer the architecture (not the HAL design) if it fails. |
| ILC properties and helper contracts for a custom system module are not officially documented and change between versions (for example, .NET 11's new interface-dispatch helper). | M0 spike; pin the ILCompiler version; keep a checked-in list of required helpers per architecture (`build/ilc-native-symbols/`, checked by `RequiredSymbolsTests`; see [the wiki](https://github.com/bizzehdee/dotOS/wiki/Runtime-helpers#the-two-kinds-of-helpers)); follow zerosharp/bflat/MOOS. |
| Targeting `linux-*` makes ILC assume Linux conventions: ELF TLS for thread statics, calls to C symbols like `memset`. | Ban `[ThreadStatic]` in the kernel; implement the C symbols in `Rt`; the user runtime implements ELF TLS properly (`PT_TLS`) so thread statics work in user code. |
| x86_64 SysV ABI has a 128-byte red zone; an interrupt in kernel mode could overwrite it. | M0 confirmed that ILC 11.0.0's x64 code never addresses memory below `%rsp` (re-checked on 11.0.1) ([wiki, Red zone](https://github.com/bizzehdee/dotOS/wiki/Toolchain#red-zone)), and `RedZoneTests` fails if a later ILC starts to. Fallback if it ever does: route every x64 interrupt through IST stacks. arm64 and riscv64 have no red zone. |
| arm64 and riscv64 are weakly ordered; code that happens to work on x86 can break there. | `Volatile`/`Interlocked` and HAL barriers wherever memory is touched by other CPUs or devices; MMIO accessors include barriers; CI runs the IPC, GC and driver stress tests on all three architectures. |
| x86-64-v2 baseline: the compiler emits SSE4.x/POPCNT. | `-cpu max` in QEMU; the kernel checks CPUID and refuses to boot with a clear message on older CPUs. |
| C# code uses FP/SIMD registers everywhere, including in trap and syscall paths. | Enable FP/SIMD before any C# runs; save full FP/SIMD state on every trap entry and context switch, on every architecture. |
| Hidden allocations (boxing, closures, params arrays, string interpolation, LINQ) in a kernel with no GC. | Roslyn analyzer in `tools/Analyzers` that fails the build; code review; allocation counters in debug builds. |
| No exception unwinding in the kernel. | Treat `throw` as a panic; return `Status` codes in the kernel and over the ABI. |
| .NET 11 rejects non-blittable `UnmanagedCallersOnly` signatures (`bool`, `char`) when runtime marshalling is on. | Use `[assembly: DisableRuntimeMarshalling]` and blittable types only at native boundaries. |
| Runtime Async is on by default in .NET 11 libraries. | Set `UseRuntimeAsync=false` and don't use `async` in kernel images. User-mode async can come later. |
| DMA from user-mode drivers can bypass memory protection without an IOMMU. | IOMMU support arrives in M11, before storage DMA; on machines without an IOMMU, only signed drivers may do DMA and a warning is logged. |
| Non-coherent DMA on some arm64/riscv64 boards. | `DmaBuffer.SyncForDevice/SyncForCpu` is mandatory in the SDK API even though it's a no-op on PCs and QEMU; a debug mode on QEMU checks that drivers call it. |
| Legacy PCI INTx routing on x86 needs the ACPI `_PRT` method. | The ACPI subsystem (M10) evaluates `_PRT`; MSI/MSI-X stays preferred for every PCI driver. On riscv64 without AIA, INTx routing comes from the device tree. |
| Device-tree and firmware variety on arm64/riscv64 boards. | Start with QEMU `virt`; one real board per architecture; quirks live in the DtPlatform driver and individual drivers, never in the kernel. |
| Surprise removal in the middle of DMA or I/O (a USB stick pulled mid-write, a PCIe device yanked). | Revoke capabilities and stop bus mastering before tearing down IOMMU mappings; SDK request tracking fails every outstanding request; FAT clean bit left cleared so the volume is checked on next mount; hot-plug storm tests in CI. |
| PCIe hot-add can run out of BAR address space if firmware reserved too little in bridge windows. | Use firmware-reserved hot-plug windows first; report "insufficient resources" for that slot instead of failing globally; bridge-window rebalancing later. |
| ACPI firmware is often buggy, and AML is firmware code running with access to hardware. | The interpreter is safe C# in a user-mode subsystem; the kernel checks each operation-region access and refuses RAM (P4); runaway methods time out; `_OSI` answers match what firmware expects from mainstream OSes; the ACPI subsystem restarts on crash. |
| A fair, topology-aware SMP scheduler is complex, and concurrency bugs appear early once every CPU runs from M5. | Host-side scheduler model and property tests; lock-ordering assertions in debug builds; stress tests with many CPUs on every architecture; start with a simpler weighted-fair core and add hybrid/NUMA refinements after it's stable. |
| The TCP/IP stack is large and parses hostile input. | Safe C# in a user-mode subsystem; fuzzing of every parser; interoperability tests against a host-side reference stack; restartable without affecting other apps. |
| The AML interpreter is one of the largest single components, and real firmware exercises obscure corners of the spec. | Build it early (M10) so it matures with the rest of the OS; test on the host against the ACPICA AML test corpus and DSDT dumps from real machines; implement opcodes in order of real-world use. |
| External PCIe (Thunderbolt/USB4) enables DMA attacks. | User authorization before enumeration, IOMMU required, refused entirely without one (§8.2). |
| **Schedule:** the full scope is roughly 6–9.5 years for one person part-time (§6.1); long projects stall or sprawl. | Staged releases (R1–R4) that each end in something usable; scope levers ready if progress is slower than planned; recalibrate estimates after M2, M5 and M7; resist adding scope before R2. |
| Limine is an external dependency (written in C). | Pin a version; the boot protocol is stable and versioned; the kernel only depends on the protocol, so a C# UEFI loader could replace it later. |
| Three architectures triple the build, test and debugging effort. | One portable core; HAL kept small; CI runs all three on every change so breakage is caught immediately rather than at the end. |
| Some x86 laptops hide the i8042 or the touchpad behind ACPI (or I2C-HID). | Probe the i8042 defensively; I2C-HID touchpads are out of scope; USB mice always work. |
| xHCI is the largest single driver (rings, contexts, hubs, hot-plug, controller quirks). | Develop against QEMU's `qemu-xhci` first, then real controllers; HID boot protocol first so input works early. |
| FAT32 has no journal, so a crash or power loss mid-write can corrupt it. | Strict write ordering (§11), clean-shutdown bit, flush on shutdown, a simple `fsck` tool, and a randomized stress test checked by `fsck.fat`. |
| Software-rendered GUI performance, especially on riscv64 without SIMD acceleration. | Write-combining framebuffer, damage-only compositing, SIMD blits where available, and no per-pixel virtual calls in the toolkit. |
| A homegrown user-mode GC (M8) has subtle bugs (missed roots, premature frees). | Host-side tests against fake heaps; a debug mode that poisons freed memory and verifies the heap after every collection; long-running stress tests in CI on all architectures. |
| Page-ownership transfer costs more than shared memory: every transfer unmaps pages from the sender and needs a TLB invalidation (cross-CPU on x64 and riscv64). | Transfer whole buffers rather than single pages; reuse buffers in swap chains and queues so mappings are recycled; batch invalidations; use large pages for big buffers; measure early (M7 benchmark) and tune. |
| One-owner pages make some POSIX features impossible (`MAP_SHARED` between processes, SysV shm, copy-on-write `fork`). | Accepted deliberately (P4). A future POSIX subsystem emulates with copying, uses copy-on-touch `MemClone` for `fork`, and reports true sharing as unsupported. CoreCLR's W^X double-mapping stays inside one process, so it isn't affected. |
| C# 15's updated memory-safety rules are a preview feature and may change. | Use them only in the trusted core as an audit aid; the hard guarantee for everything else comes from `AllowUnsafeBlocks=false` and the safe-only corlib surface, which don't depend on the preview. |
| A bug in the trusted core (kernel, runtime, GC, SDK wrappers) breaks memory safety for everything above it. | Keep the trusted core small; unsafe inventory reviewed on every change; fuzzing; host tests; hardware isolation still contains a compromised user-mode process. |
| Kernel primitives turn out insufficient for POSIX or CoreCLR when those API subsystems are attempted. | Their needs are listed up front (§2) and the key ones (futex, thread state, exception ports) are built and tested in M7; MemClone and pagers are reserved in the ABI and the memory-object design (both compatible with P4); study how Zircon and Mach host POSIX and .NET before freezing the ABI. |
| GC pauses cause visible stutter in the GUI. | Per-process collection only; allocation-free paint paths; add generations or concurrent marking (M16) if measurements show it's needed. |

## 21. Decisions

**Decided (2026-12-15)**

| Topic | Decision | Notes |
|-------|----------|-------|
| Architectures | **x86_64, arm64 and riscv64, through a compile-time HAL** | x86_64 leads; riscv64 depends on the M0-RV toolchain gate. |
| Firmware | **UEFI required; no CSM, no legacy BIOS** | Permanently out of scope. GPT boot disks with an ESP only; the kernel halts if not started through UEFI. |
| Boot and binaries | **Limine (UEFI build only) + ELF on all architectures** | Replaces the earlier x64-only C# UEFI loader + PE plan, because ILC can only produce ELF for riscv64. |
| Isolation | **Hardware user/kernel split + per-process page tables** | Software isolation in ring 0 (Singularity-style) rejected: NativeAOT doesn't enforce memory safety, so one buggy `unsafe` driver could corrupt everything. |
| User-mode GC | **Built early, as part of M8** | Drivers, subsystems and the GUI toolkit use ordinary C#. The kernel stays GC-free (D4). |
| Languages | **C# only** for everything dotOS ships | One SDK, one runtime, source-generated IPC. Future API subsystems may host foreign (C, CoreCLR) binaries. |
| Application APIs | **API subsystems, NT-style; only the Native API subsystem is built now** | The kernel ABI is private. POSIX and .NET CoreCLR compatibility can be added later as API subsystems; the kernel primitives they need (futex, thread state, exception ports, MemClone and pager hooks) are part of the design from M7. |

| Core principles | **Security, memory safety, fault isolation and one owner per physical page are core principles (P1–P4)** | They outrank features and performance, and appear in every milestone's exit criteria. |
| Physical memory | **One owner per page, system-wide** | No page is mapped into two processes at once; data moves by kernel copy or ownership transfer; pages are zeroed before reuse. Applies to drivers and subsystems too, not only apps. |
| Unsafe code | **Trusted core only** | Kernel, HAL, user runtime/GC and SDK wrappers. Apps, drivers and subsystems must be safe C#; the build and signing enforce it. |
| Users | **Single-user** | One implicit owner; app identity + capabilities + a trusted prompt for privileged actions; optional screen lock. No accounts or login (§14.1). |
| System management | **Config, Log and Package subsystems** | Crash-safe A/B configuration, structured and audit logging with crash reports, signed atomic packages with rollback (§14). |
| Developer experience | **`DotOS.Sdk` + templates + `dk` CLI + Debug subsystem + host-side driver testing** | Building, running, deploying and debugging apps and drivers should be one command each (§16). |
| Scope | **Full scope kept** (all three architectures in step, ACPI early, networking, GUI, power management) | Accepting roughly 6–9.5 years part-time (§6.1). The scope levers in §6.1 stay documented as contingency if recalibration after M2, M5 or M7 shows slower progress. |
| Framebuffer | **BootFramebuffer driver (formerly GopFramebuffer)** | GOP isn't available after `ExitBootServices`; the driver uses the framebuffer GOP left configured (or a DT `simple-framebuffer`) and never calls firmware. |

| Scheduling | **Fair, EEVDF-style, hierarchical (fair between apps, then threads), using every core and hardware thread from M5** | Topology- and hybrid-aware placement, IPC time charged to the caller, real-time class behind a capability. |
| Networking | **Core milestone (M13)**: user-mode Network subsystem with IPv4/IPv6, TCP/UDP, DNS, DHCP; NIC drivers for virtio, Intel and Realtek; per-app network permissions; TLS 1.3 client library | Wi-Fi out of scope for now. |
| Power management | **Kernel mechanisms + user-mode Power subsystem for policy**; shutdown, reboot and power button in M11; battery, lid and thermal drivers with the ACPI subsystem in M10; deep idle, frequency scaling, device runtime PM and suspend/resume in M15 | |
| ACPI | **User-mode ACPI subsystem with an AML interpreter in safe C#, built early (M10)** | Reverses the earlier "no AML" non-goal. Unlocks `_PRT` routing, ACPI hot-plug, `_OSC` native PCIe control, battery, lid, thermals, and suspend/resume in M15. |
| Driver placement | **User-mode driver domains, not in the kernel; each driver loaded once and shared over IPC** | One instance per driver serves all its devices and all clients (normally the subsystems); drivers are never duplicated per application. In-kernel drivers (hybrid kernel) were considered and rejected: a driver crash would bring down the system (P3). |

**Decided (2026-12-16)**

| Topic | Decision | Notes |
|-------|----------|-------|
| HAL shape | **One sealed class per contract per architecture, selected by one global alias per contract** | C# static classes cannot implement interfaces, and a nested `Hal.Mmu` could not be checked. `HalCheck.Verify<…>()` constrains each alias to its contract (§3.1). |
| HAL contracts in M1 | **Only `IHalCpu`, `IHalTrap` and `IHalPlatform`** | Each later milestone adds the contracts it implements, so no signature is fixed before it is used (§3.1). |
| x86 CPU vendor | **Detected in M1; `ICpuVendor` arrives with topology in M5** | Nothing vendor-specific happens before topology, and the kernel has no allocation or interface dispatch until M3 (§17.1). |
| x64 backtraces | **DWARF CFI from `.eh_frame` in M1**; frame pointers on arm64 | RyuJIT omits `%rbp` frames in most x64 functions and ILC ignores `JitFramed` (§18). |
| riscv64 in M0-RV | **The gate brings riscv64 to M1 level in one task (#7)** | The kernel needed riscv64 versions of the M1 HAL contracts to compile at all; M0-RV closes with riscv64 passing M1's exit. |
| riscv64 emulator exit | **Semihosting `SYS_EXIT`**, as on arm64 | QEMU honours it in S-mode; the sifive_test device would need an MMIO mapping in the entry stub (§18). |
| Sequencing | **M0-RV before M2** | M2 asks for riscv64 page tables; attempting the gate first lets riscv64 join M2's boot tests if it passes. If it fails, M2 writes the riscv64 formats as host-tested pure code only. |
| Frame allocator | **Bitmap**, one bit per 4 KiB frame with a next-free hint | Smallest and easiest to prove leak-free; contiguous and aligned runs are found by scanning (32 KiB of bitmap per GiB). A buddy allocator can replace it behind the same API if measurements call for it (M2). |
| Kernel slabs | **One slab cache per class, keyed by `MethodTable`**; size classes for arrays | A freed object's memory is reused only for the same type, which blunts type confusion after a use-after-free (P2, M2). |
| Large kernel objects | **A kernel virtual range, own pages per object, an unmapped guard page after each** | An overrun faults instead of corrupting a neighbour (P1 guard pages). Slabs still come from the direct map (M2). |
| Kernel out of memory | **`new` panics; never returns null.** A failable path is designed with its first caller (M7 quotas) | C# code does not expect null from `new`, and RyuJIT treats it as never null. From M7 every allocation a process causes is charged to its quota (D18) before it is made, so user input cannot reach the panic (P3). |
| Kernel allocation sites | **`[KernelAllocates]` on the method or type**; any other allocating expression is a build error | Covers `new` of a class or array, boxing, lambdas and closures, delegates, string concatenation and interpolation, `params` arrays and collection expressions. Approvals stay visible in the code (`tools/Analyzers`, M2). |
| Stack cookie | **`__security_cookie` from the best source at boot, with a warning when it is weak**: a hardware RNG when the CPU has one (RDSEED or RDRAND, `RNDR`, Zkr `seed`), the device tree's `/chosen/rng-seed` when present, mixed with counter jitter | The canary must be unknown to an attacker (P1, stack canaries). The test machines for arm64 (cortex-a72) and riscv64 (rv64) have no hardware RNG, so they boot with the warning rather than refusing to boot (M3). |
| Kernel language subset | **Generic virtual methods, variant type parameters and `catch` clauses are build errors in kernel code** (analyzer) | Generic virtual methods would need ILC's GVM tables and most of NativeAOT's type loader; without variance, casts are exact; `throw` panics, so a `catch` would never run (M3). |
| Kernel static constructors | **None at run time**: every kernel static is preinitialised by ILC, and a test fails, naming the type, if the kernel calls the class-constructor runner | A static constructor run lazily could race on another CPU, run in interrupt context or allocate before the heap exists (M3). The runner is still implemented for later user-mode code. |
| x64 timer calibration | **HPET, then the ACPI PM timer, then the PIT** | The M4 task now matches §17.1. QEMU q35 always has a PM timer, so only the first two get boot tests (`hpet=off` for the second); the PIT path is host-tested (M4). |
| x64 clock | **The TSC when CPUID reports it invariant; otherwise the HPET main counter; with neither, the TSC with a boot warning** | A TSC that is not invariant can change rate with the CPU's frequency. QEMU's TCG may not report an invariant TSC, so the tests may run the HPET path (M4). |
| arm64 platform description | **ACPI and the device tree both built in M4, and both tested** | §17.2 orders ACPI first, then DT; the DT parser already exists for riscv64. QEMU `virt` runs with ACPI and with `acpi=off` (M4). |
| riscv64 interrupt controllers | **PLIC and AIA (APLIC + IMSIC) both built in M4** | Without AIA the kernel would not boot on AIA-only machines, and the IMSIC is what PCI MSI needs (§3.2). Tested under `virt,aia=aplic-imsic` (M4). |

**Decided (2026-12-17)**

| Topic | Decision | Notes |
|-------|----------|-------|
| Scheduler exit numbers | **Equal-weight groups within 5 percentage points of each other; a latency-sensitive thread wakes within 5 ms of its due time at the 99th percentile** | The plan said "a few percent" and "its target". The tests run under QEMU's software emulation, often beside other test machines, so tighter numbers would be flaky (M5). |
| Spinlocks | **Ticket locks** | FIFO-fair, one word per lock, simple to prove correct on weakly ordered CPUs. MCS locks can replace them behind the same API if measurements show contention (M5). |
| Kernel-thread FP/SIMD state | **On the thread's own stack** | Preemption already saves the full state in the trap frame (M4); a voluntary switch is a call, so it keeps only the callee-saved FP registers and control word. The per-thread save area arrives with user threads (M6). |
| Real-time budget | **Per thread: a budget and a period, like a seL4 MCS scheduling context** | A thread that spends its budget waits for its next period. M7's scheduling-context lending moves this object between client and server, so it is built once (M5). |
| Kernel stack overflow | **An unmapped guard below every kernel stack, and an overflow detected on every architecture** | On arm64 and riscv64 a fault into a guard would push its frame onto the same stack and keep stepping down into mapped memory; their trap entries check the frame address first, and x64's double fault already runs on its own stack. Stacks are 16 KiB in 32 KiB-aligned slots, so the check is one address bit (M5). |

**Decided (2026-12-17, M6)**

| Topic | Decision | Notes |
|-------|----------|-------|
| Init in M6 | **C# compiled by ILC, on a first cut of the user runtime** | The plan has Init in safe C#; building it now proves C# in user mode in M6 rather than M8. The runtime carries only entry glue, syscall stubs, ILC's helpers and ELF TLS; M8 adds the heap and GC to it. |
| When Init dies before supervision exists | **Report, reclaim, keep running** | The kernel logs a fault report, frees the process and keeps its exit record for a supervisor (M7 IPC). The reboot-on-Init-death policy arrives with supervision (M9). |
| Where the syscall fuzzer runs | **In `build/test.sh`** | The repository has no CI service yet. Fixed seeds run on every architecture in the suite; a longer opt-in run uses a random seed and prints it. Hosted CI is a separate decision. |
| Speculative-execution mitigations | **The syscall boundary's in M6; KPTI and Spectre v2 controls in M15 (#113)** | M6 clamps the syscall number and table indexes (Spectre v1), clears kernel values from registers on return to user mode, and logs the mitigations the CPU lacks. QEMU's emulator is not affected, so tests check the mechanism, not the attack. |
| Syscall numbers | **Permanent: once assigned, never changed or reused; a new call takes the next number after the highest ever assigned** | Keeps the ABI stable for programs built against older kernels. The numbers assigned in #28 (1–5, 10–13, 20–26, 30–35, 40–46, 50–51, 55–56, 60–66) are frozen as they are; their gaps stay unused, and the next new call is 67. A withdrawn call keeps its number and returns `InvalidSyscall`. A host test pins every assigned number. |

**Decided (2026-12-17, M7)**

| Topic | Decision | Notes |
|-------|----------|-------|
| IPC message size | **4 words in registers, plus a 4 KiB IPC buffer per thread: up to 128 more words and 4 capabilities** | A call's six argument registers hold the endpoint handle, a message-info word and 4 data words, enough for most calls without touching memory. Bulk data moves as memory objects (P4), so the buffer only carries metadata. Close to seL4. |
| Quota model | **Hierarchical: carved from the creator's quotas, returned when the process dies** | The total can never exceed what the kernel gave Init, so no process tree can exhaust the system or starve another (P3). Like seL4's untyped memory and Fuchsia's jobs. Since #257 memory is no longer carved: see the decisions of 2027-01-01. |
| Process and thread creation | **`ProcessCreate`, `ThreadCreate`, `ThreadStart` in M7** | Tests build their own processes and threads from user mode, and the exception-port test needs a second thread in a process. M8's Process subsystem builds on them. |
| IRQ capabilities | **`IrqHandler` with `IrqBind`/`IrqAck` in M7, tested with the serial port's receive interrupt** | M9's drivers then use exactly this; nothing about it is test-only. |
| Assembly | **Only where C# cannot do the job, each use justified in its file; no architecture's assembly may grow past its budget** | `AssemblyBudgetTests` counts instruction lines per architecture (855 x64, 999 arm64, 1,046 riscv64 on 2026-12-17) and fails above the budget; a change that removes assembly lowers it. A reduction pass, rewriting the user-mode test programs in C# and macro-generating repetitive wrappers, is #114, after M7. Done 2026-12-19: 654 x64, 644 arm64, 515 riscv64, with the fault tests kept in assembly ([toolchain](https://github.com/bizzehdee/dotOS/wiki/Assembly-and-linking#assembly-and-the-link)). |
| Scheduling-context lending model | **Borrowed per call: a server keeps its own scheduling entity and runs on its caller's while it handles a `Call`** | The entity (weight, EEVDF state, real-time budget, in the caller's process group) goes back on the reply, and passes on through nested calls. No new kernel object or syscall. seL4's passive servers, which need a separate scheduling-context object and bind calls, were not chosen. |
| Direct hand-over | **In #39: `Call` and `Reply` switch straight to a partner that has already switched out, on the same CPU** | The cross-CPU wake behind M7's ping-pong times (69–119 µs) goes away. When the partner hasn't switched out yet, or may not run on this CPU, the entity goes to it through the scheduler. |
| Observing the charge | **Kernel test scenarios read each process's scheduling-group run time; no syscall** | Adds no permanent ABI. A call that reports CPU time waits for a user-mode need. |
| Affinity while lent | **The server thread's own** | Affinity says where code may run, so a borrowing thread keeps its own mask; the caller's mask comes back with its entity. |
| Calls queued to a dead server (2026-12-18) | **`PeerDied` once the endpoint's last capability with the Receive right is closed or revoked** | Closing a dead process's table does that for its endpoints. Queued senders and receivers complete with `PeerDied`, and later `Send`, `Call` and `Recv` on the endpoint return it at once. While any Receive capability remains (one a supervisor kept to restart the server, say), calls stay queued for the next receiver. |
| A killed caller inside a call (2026-12-18) | **Its lent scheduling entity is recalled from whichever server holds it, and the call is abandoned** | Each server in the chain carries on in its own time and finds its reply dropped. A hung or hostile server cannot keep a dead client's memory, capabilities and quota from its supervisor (P3). Waiting for the reply was simpler and was not chosen. |
| A dropped reply (2026-12-18) | **Completes with `PeerDied`** | A server that receives a new call while it still holds an unanswered one loses the first reply capability, and that caller can never be answered. Follows from the recall: every caller waiting for a reply is then paired with the one thread that can answer it. |
| Exception port binding (2026-12-18) | **A thread's port, else its process's, else the process is killed** | `ExceptionPortBind(target, endpoint)` takes a thread or a process capability with Manage. An API subsystem can bind one port for a whole app, as with Zircon and Mach. |
| Exception delivery (2026-12-18) | **A kernel-built `Call` on the port, answered by `ExceptionReply(action, state)`** | The faulting thread lends its entity, so handling runs in its time. The words carry the kind, pc, fault address and code, and the handler's IPC buffer gets the register state: general registers, pc, sp, flags and the TLS register. FP/SIMD state is left for later. |
| Futex timeout (2026-12-18) | **`FutexWait(address, expected, timeout)`, 0 waiting for ever** | pthreads and CoreCLR need timed waits. Futexes are keyed by address space and address, since no memory is shared (P4). |
| Thread suspension (2026-12-18) | **Counted; `ThreadSuspend` returns once the thread has stopped at its return to user mode or is blocked in the kernel** | `ThreadGetState` and `ThreadSetState` work only on a stopped thread (one stopped on its way to user mode, or held in an exception call), and give `WouldBlock` otherwise. This is what GC suspension and debuggers need. |

**Decided (2026-12-18, M8)**

| Topic | Decision | Notes |
|-------|----------|-------|
| User entry point | **A standard `Main()` or `Main(string[] args)`, through the `__managed__Main` ILC generates** | User programs are compiled without `--nativelib`; the runtime calls `__managed__Main` with the kernel's argument string split at spaces. Apps, subsystems and drivers start the way C# programmers expect; the kernel keeps `--nativelib`. |
| Where the user heap lives | **A window of the user half the kernel never uses, `[2^(N-3), 2^(N-1) - 16 MiB)`, at a random base the runtime picks** | Between the ELF image's ASLR range and the stack's. `StartInfo` version 3 gives N, and the runtime uses the 8 random bytes the stack cookie leaves. No syscall picks addresses, so the kernel needs no free-range search. |
| Reading a blocked thread's registers (#43) | **`ThreadGetState` also reads a thread suspended while blocked or sleeping in the kernel; `ThreadSetState` still needs a stopped thread** | Revises #41's "stopped only" for reads. The collector must scan every thread's registers, and a thread blocked in a futex or IPC wait never stops until it is woken. Its frame holds the registers it entered the kernel with; only result registers, which carry no references, can change. |
| GC stress test length (#43) | **About 30 s on every architecture in every `build/test.sh`; the 10-minute run with `DK_GC_LONG=1`, run once per architecture for M8's exit** | 10 minutes on three architectures in every run would add over half an hour to the suite. |
| Unhandled failures in user mode (#44) | **End the whole process: a new `ProcessExit(code)` syscall (73), called with 255 by the runtime's failure path** | As in .NET, where an unhandled exception ends the process. Ending only the failing thread left the others running, possibly holding locks it never let go. |
| Exception dispatch (#44) | **Not in M8: `throw` is an unhandled failure and `catch` never runs; the BCL subset uses `Try*` members** | Unwinding with ILC's EH info on three architectures is its own task. |
| String hashing (#44) | **Randomized per process: SipHash-2-4 keyed from the kernel's start-up randomness** | Keys cannot be crafted to collide (hash flooding). Hash values differ from run to run. |
| Number formatting in M8 (#44) | **Integers, bool, char and strings; `float` and `double` later** | Shortest round-trip floating-point formatting and correct parsing are substantial on their own. |
| Signature algorithm (#45) | **ECDSA over P-384 with SHA-384** | The owner's choice (P-384 over P-256). .NET signs it on the build host with no new dependency; the OS-side verifier (M11) will need our own P-384 arithmetic. |
| Where the build key lives (#45) | **The user's local data directory, made on first use, owner-only; never in the repository** | A key inside the working tree is one `git add -f` from being published. The public key travels with the images. |
| The user runtime's assembly (#45) | **Its own trusted assembly, `DotOS.Runtime.dll`, compiled by ILC beside each program** | Safe kinds compile with unsafe disabled, which the runtime cannot be; the compiler then enforces the split rather than an analyzer alone. Raw syscalls are internal, visible to test programs only. |
| Where the IPC library lives (#46) | **In `DotOS.Runtime`, as a public, safe `DotOS.Ipc` namespace** | No new assembly or ILC input; generated code compiles in safe projects because it uses only that public API. |
| What generated IPC carries (#46) | **Integers, bool, char, enums, string, byte[] and ReadOnlySpan&lt;byte&gt; (in only), capability handles, and out parameters of those; methods return Status** | Covers the Name and API subsystems' needs without making struct layouts part of the wire format. |
| How the SDK is delivered (#47) | **A NuGet package (`DotOS.Sdk`) for projects outside the tree, packed into a local source by `build/pack.sh`; the tree's own projects keep `src/Directory.Build.targets`** | Nothing in the tree needs the package before it is built; the SDK reuses the same kind rules. |
| What `dotnet build` of an SDK project gives (#47) | **IL only, safe-checked, with the analyzers and the IPC generator; `dk image` makes the native, signed image through `build.sh`** | One native pipeline; `-p:DkArch=all` inside MSBuild comes later (§16). |
| How `dk` is installed (#47) | **A .NET local tool (`dotnet tool install DotOS.Dk` into a tool manifest, run as `dotnet dk`)** | No machine-wide install; each project pins its version. |
| How Init starts programs (#48) | **A loader in the user runtime: the kernel gives Init a read-only copy of the initrd, and the loader builds each child with `ProcessCreate`, memory objects mapped into it, `CapGrant`, `ThreadCreate` and `ThreadStart`** | The owner's choice over a kernel spawn call. The kernel keeps no loading path but Init's; the M9 Process subsystem reuses the loader. The creator keeps the child's memory objects until it ends. |
| Randomness for user loaders (#48) | **`RandomGet` (74): 64 bits from `KernelRandom`, with no capability needed** | Each child needs fresh ASLR and start-up randomness, which a seed in the creator's `StartInfo` cannot give for every child. A pseudo-random function's outputs reveal neither its key nor other callers' values. |
| A memory object's size (#48) | **`CapInfo` gives it in bits 32–63; the rights stay in bits 8–31** | Whoever receives a memory object must know its size to map it; Init learns the initrd's this way. No new call. |
| Name's namespace (#48) | **Flat dotted names: 1–64 letters, digits, `.` and `-`; `Register`, `Lookup`, `Unregister`** | The owner's choice. Hierarchy and per-prefix ownership can come later without changing callers. |
| Who owns a name (#48) | **The badge of the Name capability that registered it first; only it may replace or remove the name; anyone may look up** | The owner's choice. Init gives each component its own badge, so a restarted component takes its names back. Manifests narrow this in M9. |
| What a lookup returns (#48) | **A copy of the registered capability, kept narrowed to Send and Transfer and badged as the service chose** | The owner's choice. Per-caller badges would need a server to close a minted capability after each reply, and badges are only trustworthy while Init alone mints them; per-client identity comes with M9's sessions. |
| Stopping a service in M8 (#48) | **Init revokes and closes the service's endpoint; the service's receive ends and it returns** | No kill call exists yet; closing the last Receive capability is authoritative and needs no message a client could forge. |
| How apps get Name identities (#49) | **Name mints them: badges from 2^32 for callers whose badge has the delegator bit (62), which only Init gives out (to ApiNative)** | The owner's choice. Only Name and Init hold Name's endpoint unbadged, so no one else can forge an identity; ApiNative proxying Name or minting badges itself were the alternatives. |
| Where ApiNative gets app images (#49) | **Init moves a copy of the initrd to it** | The owner's choice. ApiNative then holds its apps' capabilities, as their supervisor will in M9. About 1–2 MiB more memory. |
| Which executables carry the subsystem note (#49) | **Every user image, `native` for all of ours today; ApiNative requires it, Init does not check it** | The owner's choice, as plan §2 says. |

**Decided (2026-12-19, M9)**

| Topic | Decision | Notes |
|-------|----------|-------|
| How a driver's manifest is made (#50) | **`dk-manifest` reads the attributes from the compiled IL (System.Reflection.Metadata) and writes `driver.manifest`; analyzer rules DK2001–DK2004 check them at compile time** | The owner's choice over a generator embedding the text in every image. No driver code runs to describe it, and one parser's rules apply at compile time, at build time and in Device. |
| Where driver attributes live (#50) | **A new `src/User/Sdk.Drivers` (`DotOS.Drivers`)**, which #53 extends with RegisterBlock, Irq, DmaBuffer and PCI config | The owner's choice, as plan §5's layout has it. |
| Manifest match keys (#50) | **One `match = <key>` line per key** | A device-tree compatible such as `arm,pl011` holds a comma, so a comma-separated list cannot carry it. |
| Driver signature (#50) | **One ECDSA P-384 record over the ELF and its manifest** | As decided for #45 (P-384), corrected in §8.1 from Ed25519. Binding both stops a signed manifest being paired with another ELF, or the reverse. |
| Raspberry Pi boot (M17) | **dotOS's own boot shim on every Pi, loaded by the Pi firmware, handing the unchanged kernel the Limine boot protocol** | The owner's choice over fixing the community edk2 UEFI port, which does not read the Zero 2 W's SD card: bounded effort, all our code, and testable on QEMU `raspi3b`. A second boot path that must track the Limine protocol the kernel uses; no UEFI on the Pis. |
| Pi firmware files (M17) | **Fetched at build time from a pinned raspberrypi/firmware release, checked by SHA-256, licence copied; never committed** | Closed-source binaries under Broadcom's redistribution licence stay out of the public repository, as Limine and OVMF already do. |
| Running from USB on the Pis (M17) | **The SD card boots (firmware, shim, kernel, initrd); the system runs from a USB drive** | The same layout on all four boards: the Zero 2 W's ROM cannot boot from USB, and the 3B needs a one-time OTP change. |
| M17's placement and testing | **Last, after M16; QEMU `raspi3b` tests plus a written hardware checklist run on the boards and PCs before it closes** | The owner's choice. M15 keeps only the riscv64 board; its AMD/Intel and arm64 parts, and its real-laptop power and suspend checks, moved here. |
| Driver ABI version (#50) | **`major.minor`, now 1.0; same major and no newer minor loads** | §8.1: minor versions only add methods. |
| Scope of #54 | **`MmioMap`, `DmaAlloc` and `DmaSync` join MSIs and the x86 I/O bitmap in #54** | The owner's choice: one task gives drivers every hardware call, which #53's `RegisterBlock`, `Irq` and `DmaBuffer` wrap. |
| Where hardware authority starts (#54) | **One `HardwareRoot` capability, Init's fifth initial handle, passed to Device; `HardwareCreate` carves MMIO, port and IRQ capabilities from it** | The owner's choice. The kernel checks each carving against the memory map, its own devices and earlier carvings, so even the root cannot reach RAM or the kernel. |
| MSI controllers (#54) | **The local APIC, the GICv3 ITS, GICv2m and the riscv64 IMSIC** | The owner's choice, all three architectures. The ITS takes the requester id as the device id: IORT and `msi-map` translation wait for hardware that needs them. |
| Revoking hardware (#54) | **A mapping or port grant lasts while the capability it was made through stays in its table: closing, revoking or transferring it unmaps the region or closes the ports at once, on every CPU** | Taken during #54 as the secure default (P1: the capability is the authority), not put to the owner. Tied to the object instead, a driver would keep its registers and ports after Device revoked its capability, for as long as Device held its own. Ports close through a TLB shootdown that reloads each CPU's bitmap. |
| Where drivers' pointer code lives (#53) | **Small bounds-checked primitives in the trusted user runtime (`DotOS.Runtime`); `Sdk.Drivers` stays safe C# and wraps them** | The owner's choice, as the runtime's `Ports` already does. Over a new trusted assembly, which would be one more to sign and review. |
| How a driver gets DMA memory and MSIs (#53) | **A per-device capability, `DeviceGrant` (type 10, the reserved `DmaRegion` renamed), carved from the root: it fixes the device's requester id, a DMA page quota and an MSI count, and `DmaAlloc` and `MsiConfigure` accept it** | The owner's choice. A driver allocates for its own device only, within its quota, without holding the root. Over Device allocating for every driver, which costs an IPC round trip per buffer. |
| Spans over DMA memory (#53) | **A `DmaBuffer`'s addresses are never reused after `Dispose`**, so a `Span<byte>` that outlives it faults instead of reaching other memory | The owner's choice. It costs only address space. Over copy-only access, which departs from §4's `Span<byte>`. |
| The driver `Irq` API (#53) | **Blocking: `Wait(timeout)`, then `Acknowledge()`**, a thread per interrupt source; `NotifyWait` gains a timeout | The owner's choice. It needs no async support from the runtime. |
| #56 before its drivers | **Process, Input, Time and Console are built against IPC interfaces (`IInputSource`, `IClockSource`, `IConsoleDevice`) and tested with test-only sources; #55's drivers plug into the same interfaces** | The owner's choice, keeping the order #54, #53, #56, #51, #52 over doing Device and the drivers first. |
| Who starts programs (#56) | **The Process subsystem: it holds the initrd copy and the loader, and Init, Device and ApiNative ask it over IPC (spawn, wait, exit code, arguments); Init starts only Name and Process itself** | The owner's choice. One place enforces the subsystem note and policy, over keeping the loader a library that each starter uses. |
| Console output before drivers (#56) | **Console writes to registered `IConsoleDevice`s; until one registers, it falls back to `DebugPrint`, which reaches the serial line** | The owner's choice. Tests read it from the serial output. |
| Time's first scope (#56) | **Monotonic time from the kernel clock and wall-clock UTC set by a clock source; no time zones** | The owner's choice. Time zones and SNTP come with storage and networking (M11, M13). |
| Where #51's device nodes come from | **Device offers the interface bus drivers will use (a node's match keys and its resource capabilities); #51's tests report QEMU's edu device through a test bus program, and #52's bus drivers plug into the same interface** | The owner's choice, over Device scanning PCI itself for now, which would be thrown away and break "bus drivers are ordinary drivers". |
| Driver signatures in user mode (#51) | **Device verifies every package's ECDSA P-384 signature over its ELF and manifest from the start, with SHA-384 and P-384 verification written as a safe user library and tested against the host's System.Security.Cryptography** | The owner's choice of the secure default, over trusting the initrd's drivers until a later task. |
| The `drv` commands (#51) | **Device offers List, Load, Unload and Reload as admin-only IPC methods; the `drv` command becomes a thin client once a shell exists** | The owner's choice, over a `drv` program now. |
| Who carves bus drivers' child resources (#52) | **Device, which gets the hardware root back: a bus driver describes each child's resources (kind, base, size, line, requester id) and Device checks and carves them** | The owner's choice. Bus drivers never hold the root (least privilege), over each bus driver carving for itself. |
| Firmware tables in user mode (#52) | **The kernel keeps read-only copies of the ACPI tables and the device tree, handed out as memory objects through a `HardwareCreate` kind; Device passes them to the platform driver** | The owner's choice. The copies outlive the reclaimed boot-loader memory, over mapping the firmware's own ACPI memory read-only, which still leaves the device tree needing a copy. |
| x86 fixed devices before AML (#52) | **AcpiPlatform reports COM1, the i8042 and the CMOS RTC at their standard ports and lines when the FADT says they exist (IAPC_BOOT_ARCH), and PCI host bridges from the MCFG; M10's AML-based enumeration replaces it** | The owner's choice, so #55's Ps2 and CmosRtc drivers have nodes to bind to on x64 before M10. |
| Which UARTs the drivers drive (#55) | **Only UARTs the kernel does not use: it keeps its console UART (and riscv64's SBI console UART is reserved too); the drivers serve Console through any other UART** | The owner's choice. Kernel logging and panics never depend on user mode, over the kernel handing its UART over. |
| How drivers feed the subsystems (#55) | **Init gives Device source and admin capabilities to Input, Time and Console; a driver's manifest names what it feeds (`feeds = input, time, console`), and Device passes it the matching capabilities with each device** | The owner's choice: least privilege per manifest, drivers push, over subsystems pulling from published interfaces. |
| Testing PS/2 end to end (#55) | **The integration harness drives QEMU's QMP socket (`send-key`, `input-send-event`) and checks what reaches Console and an Input subscriber** | The owner's choice, over a self-test and recorded byte streams only. |
| BootFramebuffer's first scope (#55) | **Validate the boot framebuffer (Limine's, or the device tree's `simple-framebuffer`), map it write-combining, and publish `IDisplayDevice` with its geometry and fill and blit calls; a test checks a pattern with a QMP screendump** | The owner's choice; the Display subsystem comes in M14. |
| Driver instances' quota (#55) | **Device starts every driver instance with 8 MiB, 8 threads, 32 capabilities and CPU weight 16; Init gives Process CPU weight 896 and 1536 capabilities** | The owner's choice. The service-sized default (weight 64) used Process's CPU weight up after three drivers; a small fixed quota keeps per-driver isolation, over drivers sharing Device's quota or only raising the pools. |
| Wall-clock time on arm64 under UEFI (#55) | **The kernel asks Limine for its date at boot; Device makes a `bus:boot-clock` node from it, whose driver gives Time that time plus the time since boot, on every architecture. `pl031-rtc` binds only where the device tree leaves the PL031 enabled** | The owner's choice. edk2 disables the PL031's node to keep it for its runtime `GetTime`; respecting that and seeding from Limine, over leaving arm64 without UTC or driving the PL031 regardless. |
| Surprise removal's order (#57) | **Device tells the driver first (`RemoveDevice(dev, surprise: true)`: fail outstanding requests, stop touching the device), then revokes; orderly removal has the same order with `surprise` false** | The owner's choice: real hardware reads all-ones after a surprise removal, so a driver told first never faults; over revoking first behind an all-ones page. |
| What a removed device's clients see (#57) | **A new `Status.DeviceRemoved` (14): the kernel gives it for a call through an endpoint whose receiving side was closed with that reason, as Device closes a removed device's endpoint** | The owner's choice, over `PeerDied` with documentation. |
| Waking a driver thread waiting on a removed device's interrupt (#57) | **The SDK: `DeviceContext` marks the device's `Irq`s closed and signals them before `RemoveDevice`, so `Irq.Wait` returns `DeviceRemoved`** | The owner's choice, over the kernel waking waiters on revocation. |
| An instance with no devices, and #57's tests (#57) | **Stopped 30 s after its last device goes; tested with device-tests as a bus reporting and removing edu at runtime, orderly and by surprise. PCIe hot-plug through QMP waits for M11** | The owner's choice. |
| How a restarted subsystem's clients reconnect (#58) | **Init restarts a subsystem on the endpoint it already owns, so clients' capabilities stay valid; calls made while it is down wait for the new instance, and only a call the dead instance had received ends with `PeerDied`. The subsystem rebuilds its state (Console subscribes to Input again; Device reloads the drivers that feed a restarted Time or Console)** | The owner's choice, over fresh endpoints re-registered with Name. |
| Supervisors' restart policy (#58) | **Device's: restart after 100 ms, doubling to 5 s; give up (logged, marked failed) after more than 5 crashes in a minute. Init, Device and ApiNative share it** | The owner's choice. |
| Which apps ApiNative restarts (#58) | **Only an app whose manifest says `restart = on-crash`; a clean exit is never restarted. The manifest is a `<program>.manifest` member beside the program in the initrd, in the drivers' `key = value` form, which #59 extends** | The owner's choice. |
| Losing a core component (#58) | **Name is restarted like any subsystem. Process's death, giving up on Name, or Init's own death is core loss: Init (or the kernel) logs it and the kernel restarts the machine; under QEMU the run ends with failure. A given-up ordinary subsystem is logged and the system runs on without it** | The owner's choice. Process is not restarted: running programs outlive their creator and only Process holds their handles, so a new Process could not take them back. |
| Whose capabilities come from a manifest (#59) | **Apps': ApiNative grants an app only the services its manifest declares and policy allows. Subsystems keep the fixed grants Init's code gives them, listed in the toolchain doc and checked by a test that each starts with exactly its list** | The owner's choice, over manifest-driven grants for subsystems too. |
| The policy that bounds an app's manifest (#59) | **Built into ApiNative: an app may hold client capabilities to Time and Console and a subscriber's to Input, besides its ApiNative endpoint and Name identity; never a source or admin role, Device or Process; at most 64 MiB, 32 threads and 256 capabilities. A manifest asking for more is refused** | The owner's choice, over a signed policy file. |
| Protecting an app's manifest (#59) | **The app's signature covers its ELF and its manifest, as a driver's does; Process verifies it with the build key in user mode before ApiNative starts the app, and refuses a tampered or unsigned app** | The owner's choice, over trusting the initrd until storage (M11). |
| How granted services reach an app (#59) | **As initial handles in fixed slots after its ApiNative endpoint and Name identity: Time, Console, Input; a service not granted leaves its slot empty, and `DotOS.Api` says `NotFound`** | The owner's choice, over looking them up through Name. |
| Who a log event is from (#60) | **Each component's supervisor mints its Log capability, which Log records under the component's name: Init for subsystems (`system.<name>`), ApiNative for apps (`app.<name>`), Device for drivers (`driver.<name>`). A delegator mints only under its own prefix, so no component writes as another; reading other streams needs a reader capability** | The owner's choice, over names the writer declares. |
| What Log holds besides components' events (#60) | **A hash-chained security audit stream (SHA-256, append-only); crash reports, which a supervisor asks for, with the fault the kernel recorded (a new `ProcessExitRecord` call) and the component's last lines; and the kernel's own log, read from a new kernel ring with a read-only copy of the hardware root** | The owner's choice, all three. Reading the kernel ring needs a capability, since kernel lines carry kernel addresses. |
| Config before storage (#60) | **Typed settings declared in a manifest (`config.<key> = int\|bool\|string <default>`), served with in-memory overrides from the component's own section capability (lost at reboot until storage), and change notifications; sections minted by supervisors as Log's writers are** | The owner's choice, over read-only defaults. |
| The trusted prompt in text mode (#60) | **Only a holder of Console's prompt role may ask. While a prompt is up, Console holds back every other write and sends keys only to the prompt; the prompt is framed by a marker Console strips from all other output, so no app can print it. Question and answer go to the audit stream** | The owner's choice, over an input lock alone. |
| Quotas with Log and Config (#60) | **Process's pool grows to 320 MiB and 2048 capabilities; Log and Config get 8 MiB each; driver instances get 64 capabilities (up from 32)** | Measured: Log and Config at the 16 MiB default filled Process's 256 MiB, and each live device's Log writer and Config section pushed edu-driver past 32 capabilities. |
| The Debug subsystem's transport before M11 (#61) | **A minimal virtio now: a modern virtio-pci transport and a split virtqueue in the driver SDK, and a one-port virtio-console driver the Debug subsystem talks GDB's remote protocol through; M11's virtio-blk and virtio-net reuse the transport** | The owner's choice, over a second UART (x64 only) or deferring the Debug subsystem to M11. |
| What the first debugger can do (#61) | **Attach to an app by name in developer mode; stop and continue its threads, read registers and memory, list threads, and report its faults through its exception port. Breakpoints and single-step, which need a kernel call to write code under W^X, come later** | The owner's choice, over full breakpoints now. |
| Who enforces developer mode (#61) | **The Process subsystem, which holds every program's capability: it asks the owner itself through the trusted prompt, once per boot, and gives the Debug subsystem nothing until the answer is yes. Only apps can be debugged, never subsystems or drivers** | The secure default. The Debug subsystem parses untrusted input from a serial line, so it must not be able to skip the question. |
| The shell's serial input (#149) | **Two capability-gated kernel calls on the port the kernel logs to, held only by Console** | The owner's choice, over a virtio-console or giving the port to a driver: it works in the terminal `run.sh` runs in, and on a board with one serial port. |
| Serial typing and the trusted prompt (#149) | **The serial line may answer it, as a keyboard may** | The owner's choice, over keyboard only: a board without a keyboard could not answer otherwise. Whoever holds the serial line can therefore approve. |
| The simulated virtio-blk device (#61) | **Host implementations of RegisterBlock, Irq and DmaBuffer in DotOS.Sdk.Testing, a virtio-blk model (modern PCI transport, one queue, read, write, flush), and the SDK's virtqueue driven against it in host tests** | The owner's choice, over the model alone. |
| Naming processes (#125) | **A creator names a process before its first thread (`ProcessSetName`, needs Manage); the runtime's loader names every program after its member, a driver after its package. The name appears everywhere the kernel names a process: its threads, `DebugPrint` lines (`user device: serving`) and fault reports; programs drop the name prefix they printed themselves** | The owner's choice, over names in fault reports only. |
| Firmware's access to hardware (#63) | **The kernel checks and does each operation-region access, for the one holder of a `FirmwareRegions` capability** | The owner's choice, over giving the ACPI subsystem its own port and MMIO capabilities, or a mix. A range has one holder, and firmware shares registers with drivers: on q35 the interrupt-routing registers are in the chipset function's configuration page. |
| Who reports the firmware's devices (#65) | **The ACPI subsystem itself, with a capability to Device that can report nodes and describe resources, nothing else; acpi-platform goes** | The owner's choice, over a driver between them that would only pass the same numbers on. Device and the kernel check every resource. |
| Wired interrupts that devices share (#65) | **The kernel lets several handlers hold one level-triggered line, and unmasks it when all have acknowledged** | The owner's choice, over one driver a line, which leaves devices on real machines without an interrupt. The cost: a driver that never acknowledges blocks the others on its line. |
| The ACPI interrupt (#66) | **The kernel gives the ACPI subsystem the one line that the FADT names, through the capability it already has** | The owner's choice, over letting it ask for lines, or Device passing it one. Code that runs the firmware's bytecode can name no interrupt. The cost: arm64's event device, whose line only bytecode names, needs an answer of its own (#69) |
| The firmware's notifications (#66) | **ACPI tells Device, which passes them to the driver it bound** | The owner's choice, over drivers asking ACPI for them. Device already knows who drives what, and drivers need no capability to the ACPI subsystem for it |
| How drivers ask the firmware (#67) | **A handle per device from the ACPI subsystem, passed on and taken back by Device, that reaches only that device and a fixed list of standard objects** | The owner's choice, over a handle for any method of the device, or the ACPI subsystem reading for the drivers. A driver cannot run firmware code that nobody has looked at. The cost: an object that is not on the list needs a change to the ACPI subsystem |
| Critical temperature before M11 (#67; since #79 it shuts the machine down) | **Fans on, log it and publish it; nothing powers off** | The owner's choice, over powering off at once. The orderly shutdown comes with M11, and the hardware's own protection applies until then |
| arm64's event interrupts (#69) | **A small driver holds the Generic Event Device's interrupts and asks the ACPI subsystem to run the method** | The owner's choice, over the kernel giving the subsystem a line it asks for, or Device passing it one. The code that runs the firmware's bytecode holds no interrupt which that bytecode named. The cost: one more process between an event and its method |
| M10's battery (2026-12-24) | **Reported from a firmware table that the test adds to QEMU; a real laptop's battery is checked in M17 (#137)** | The owner's choice. The exit asked for QEMU's `acpi-battery` or a real laptop, and QEMU 10.2.1 has no such device |
| How disk data travels (#70) | **In a memory object that moves to the driver and back; the driver copies it once, to or from its own DMA memory** | Over giving the disk the caller's memory directly, which needs a kernel change and, until the IOMMU (#73), would let a device reach memory of other processes. The cost: one copy per request |
| Who may open a disk (#70) | **Only a caller with Device's `Storage` role, which will be the Storage subsystem; not admins, the shell or the debugger** | A disk's blocks reach every file on it, whatever the filesystem allows (P3) |
| Write order for filesystems (#71) | **`IBlockDevice.Barrier()`: what was written before it reaches the medium before what is written after it** | Over a `Flush` for each step of §11's order, which would empty the cache each time. A disk's own driver does a flush for it |
| Taking a disk out in order (#72) | **One path in Device for the user, the firmware and a slot's button: Storage writes its cache out first, and if that fails the disk stays** | Over cutting the power regardless, which loses what was written. A disk that must leave anyway can still be pulled out |
| A disk that comes back (#72) | **It is a new disk: old sessions stay dead, and unwritten changes are never written to it** | Over keeping the cache for its return: it may have been changed elsewhere, or be another one |
| Who runs filesystem drivers (#75) | **Device, as every other driver; FileSystem reports each volume to it with a session that Device can take back** | The owner's choice, over FileSystem loading them itself. There is one place that checks signatures, restarts drivers and revokes what they had |
| Which volume is the system's (#77) | **The partition the kernel was loaded from: Limine gives its unique GUID, and the kernel passes it to Init alone in `StartInfo`** | The owner's choice, over the first EFI partition found or an id in a configuration file. A disk that is plugged in is not taken for the system. The limit: an exact copy of the system disk has the same GUID, and the one found first is used |
| Where data disks are (#77) | **In `/Volumes/<name>`, as every other volume; `/Data` and `/Home` are folders on the system volume** | The owner's choice, over a marked partition for them on the boot disk or on any disk. Nothing written on a disk gives it a special place |
| How an app gets its directory (#74) | **By asking ApiNative, with no line in the manifest; ApiNative holds a capability to `/Data` alone** | The plan's default, given as an app's Log writer and Config section are. A bug in ApiNative reaches apps' data, not the system's or the owner's files. A directory that the owner grants through a file dialog needs a display first |
| How the initrd becomes files (#76) | **Init gives Storage a copy of the archive, which Storage lists as the read-only volume `initrd.p0`; the `ram-fs` driver shows its files** | The owner's choice, over a RAM drive that can be written, or leaving it until something needs it. Drivers and restarts work as for disks. The cost: a copy of the archive, about 16 MB |
| How many volumes a filesystem driver has (#76) | **One: each volume gets a process of its own (`instances = per-device`), with 16 MiB** | Over one process for all of them. What is on a disk is untrusted, and a volume that brings its driver down takes no other with it. The cost: memory for each volume |
| The order of writes on FAT32 (#76) | **Changes to directories and the FAT are written in groups, ordered by barriers** | Over ordering each operation by itself: Storage has to write to the disk whenever a block changes again after a barrier, so that would cost several flushes per write. The cost: up to a second's changes more are lost with the power |
| Damaged partition tables (#71) | **The GPT's second copy is used and nothing is repaired; a table with any contradiction is refused whole** | Storage never writes a table, so it cannot make damage worse. The disk's bytes are untrusted |
| Package signatures (#108) | **ECDSA P-384 with SHA-384, as for drivers and apps** | The owner's choice, over Ed25519, which this plan named for packages: one algorithm and one verifier to trust, and it exists already. Ed25519 comes with the crypto library in M13 for what needs it. |
| Who programs the IOMMU (#73) | **The kernel** | The owner's choice, over a process. It is the kernel that frees memory, so it can close a page to the device first, also when the driver and Device were killed |
| Addresses behind an IOMMU (#73) | **The physical address; the IOMMU only limits** | Over addresses of its own for each device: a driver works the same with and without one, and a driver could learn a physical address either way |
| A device without a grant behind AMD's IOMMU (#73) | **Its entry is valid and has no translation** | Over one with a translation that allows nothing: both refuse on hardware, but QEMU lets the second through, so only the first can be tested |
| Who stops the system (#79) | **Power decides, Init stops everything** | The owner's choice, over Power doing both. Init supervises every subsystem and has the order already; Power needs no right to end any of them |
| A critical temperature (#79) | **Shuts the machine down in order** | The owner's choice, over leaving it to the hardware's own protection. The fans still come on |
| Who reads the drivers on the disk (#80) | **Device, with a capability that only reads; only Package writes there** | The owner's choice, over Package or Init reading them for Device. Device checks what it loads either way, and depends on no other subsystem but FileSystem |
| Which drivers stay in the initrd (#80) | **What reaches the disk, and the console** | The owner's choice, over the disk's alone: with a broken disk there is still a shell. The clock at boot stays too, for the times of files |
| How a driver is stored (#80) | **One archive for each version, the highest number that is whole and signed counts** | Over a file that names the current one, as apps have: a driver has no resources, so one file is all of it |
| Where the shell may write (#174) | **Everywhere but in `/System` and `/Apps`** | The owner's choice, over the whole volume. Drivers and installed apps change only through Package |
| How a USB class driver reaches its device (#82) | **By calls to `xhci`, which has a session for each interface; Device hands it over** | The owner's choice, over DMA memory shared with the controller. A class driver reaches its own interface and nothing else. The cost: a call and one more copy for each transfer |
| Who deals with USB hubs (#82) | **A driver of their own, `usb-hub`, which tells `xhci` what is on each port** | The owner's choice, as planned, over `xhci` itself. What a hub says is read outside the process that has the controller; `xhci` checks each claim |
| What keeps two USB devices from answering to address 0 (#82) | **`xhci` lets one port at a time be reset, and turns that port off itself unless its device comes up** | Over leaving that to `usb-hub`, which can be killed between the reset and the address |
| EHCI (#85) | **Moved from M12 to M17, still only if a machine needs it** | The owner's choice, over dropping it or writing it now. xHCI is in every newer PC, and the Pis need DWC2 |
| Igc and Realtek network drivers (#178) | **In M17, with the PCs** | The owner's choice, over writing them in M13 against a simulation only: QEMU emulates neither card |
| Which time servers are asked (#89) | **Those that the network names by DHCP, or that the owner sets; no others** | The owner's choice, over a public server as a fallback. Whoever runs a server sees the machine's address and when it is on. On a network that names none the hardware clock's time stands |
| How far SNTP moves a clock (#89) | **By a day at most when a hardware clock had set it; a larger difference is refused and logged** | The owner's choice. The answers are not authenticated, and a forged date makes expired certificates valid. A day also mends a hardware clock that runs on local time |
| TCP keep-alive (#90) | **An option of sockets in the native API, off by default (RFC 9293 §3.8.4); the stack gets it with them** | The owner's choice; #88 left it out |
| "Async-friendly" sockets (#90) | **Calls that wait with a time limit, forms of them that return at once, and one signal for as many sockets as an app likes; no `Task`** | The owner's choice, over bringing `Task` and `async` to the corlib first. Methods with them can come on top |
| What apps may do with the network before #91 | **Only an app whose manifest says `network`, and only outwards: connections it opens, UDP to whom it wrote to first, names** | The owner's choice. Nobody can reach an app from outside until there is a permission for it |
| Who lets an app be reached from outside (#91) | **Its signed manifest names the ports, and the owner says yes at the trusted prompt the first time** | The owner's choice, over the manifest alone, with which nobody might notice that a port is open |
| The local network and the internet (#91) | **Separate permissions in the manifest** | The owner's choice. An app for the internet cannot probe the devices at home, and one for a printer cannot send anything out |
| The firewall (#91) | **For each app: nothing comes in that was not allowed, and the owner can block an app; no rules by address** | The owner's choice |
| Whose certificates are trusted (#93) | **Mozilla's list, pinned by version and checksum and fetched when the image is built; the owner can add and remove some, an app can bring its own** | The owner's choice, over none by default and over a short list of our own |
| Signatures of certificates (#93) | **RSA of 2048 to 4096 bits and ECDSA P-256 besides P-384 and Ed25519, only to check; no SHA-1** | The owner's choice. Almost every web server has one of the two. What is checked is public, so timing tells nothing |
| Where packages come from (#92) | **Only repositories that the owner adds; a new system knows none** | The owner's choice, over an address set when the image is built |
| When updates are looked for (#92) | **Only when asked, by `pkg update`** | The owner's choice, over a daily check. No server learns when a machine is on |
| How long a repository's index counts (#92) | **Until a date in it, 30 days by default, and never one older than the last** | The owner's choice. Nobody can hide updates for ever; whoever keeps the repository has to sign regularly |
| Who gets the keys once there are windows (#94) | **Display alone reads the input and hands keys to the window with the focus, or to the text console when none has it** | The owner's choice, over switching between the two with a key. What is typed into a window never reaches the shell |
| What the screen shows without windows (#94) | **The text console** | The owner's choice, over a plain background. A PC without a serial line has a shell and the trusted prompt, also when the desktop fails |
| Which apps may open windows (#95) | **Those whose manifest says so, without a question** | The owner's choice, over every app and over asking each time. An app that has no business on the screen cannot imitate one that has |
| An app's access to all input (#95) | **None: the permission goes** | The owner's choice, over keeping it for machines without a screen. No app can read what is typed into another; shortcuts for the whole system need a narrower design of their own |
| Files elsewhere, for apps with windows (#96) | **A dialog of the system, as a task of its own (#186); the toolkit's dialog shows the app's own folder** | The owner's choice, over doing both in #96 and over own files only. The app never sees what the person did not pick. |
| The font of windows (#96) | **DejaVu Sans and DejaVu Sans Mono** | The owner's choice, over Inter with JetBrains Mono and over Noto. A free licence, many scripts, and made for screens. |
| The system's name (#188) | **dotOS; DotKernel is only the kernel's internal name** | The owner's choice, over renaming only what developers see and over changing visible texts only. Done before the desktop and before tools for developers, and before any release. |
| The text console once there is a desktop (#97) | **The desktop takes over fully; a shell is in the Terminal app (#99), or the machine is started to the text console by its command line** | The owner's choice, over a key combination that switches and over a console behind the windows. |
| Work after the milestones that there are | **No milestones: tasks alone, in the order of what they depend on** | The owner's choice (2026-12-30): phases are of no use once there is a working platform. |
| Debuggers for VS Code (#192, #204) | **GDB's own DAP server and Microsoft's C/C++ extension** | The owner's choice, over one of them. The first covers every architecture and open builds of VS Code. |
| The dotOS extension (#210) | **Debugging only at first; a file to download, then the Marketplace and Open VSX** | The owner's choice, over no extension and over a full one. |
| Debugging drivers and subsystems (#205) | **Only from outside, through QEMU** | The owner's choice, over also doing it in developer mode. Nobody in a running system gets into its trusted parts. |
| The owner's yes to a debugger (#195, #207) | **One question, for reading and changing the app and for reading the logs; it says all of that** | The owner's choice, over a question for each. |
| When the Debug subsystem runs (#196) | **Only on a machine that has the debug line** | The owner's choice, over always on developer images. |
| C# extensions for VS Code (#190, #203) | **The C# extension and C# Dev Kit are both recommended** | The owner's choice. All has to work with the first alone, because of the licence of the second. |
| Where SDK packages come from (#211) | **nuget.org, GitHub Packages or a local folder: the developer chooses** | The owner's choice, over a single one. |
| Development machines (#209) | **Linux, WSL, macOS and native Windows** | The owner's choice, over leaving native Windows out. |
| A project kind for apps with windows (#202) | **None: `App`** | The owner's choice, over `GuiApp`. Any app may write to a terminal, show windows, or do both, as its manifest allows; `samples/` has an example of each (#212). |
| When permissions get their place in the core (#213) | **Before the apps (#99)** | The owner's choice (2026-12-30). File Manager, Text Editor and Settings then use them from the start. |
| Where the owner's decisions about permissions are (#213) | **In a small trusted service that starts with the core, enforced by the kernel's capabilities** | The owner's choice, over the kernel itself: policy there would make the most critical part larger and protect nothing more. |
| What the owner can answer (#213) | **Allow, only this time, don't allow** | The owner's choice, over also "while using the app" and over yes and no alone. |
| Harmless permissions (#213) | **Given on installation, always listed, and the owner can switch them off**; since #223 the network is not among them | The owner's choice, over asking for each and over not showing them. Many questions teach people to say yes. |
| An app that is refused (#213) | **Is told that it is not allowed** | The owner's choice, over giving it empty data. It can say what does not work; it can also refuse to run without. |
| Permissions that are not used (#213) | **Expire after some months, and the app has to ask again** | The owner's choice, over keeping them until the owner changes them. |
| Where the documentation is | **In the GitHub wiki; this plan stays in the repository** | The owner's choice (2026-12-30), over `docs/toolchain.md`, which had grown to one long file for contributors. The wiki also covers use, the SDK and terms. A comment in the source names a page as "wiki page X" |
| Who draws a window's frame (#97) | **Display, with the app's name before its title** | Over the app or the desktop drawing it: then an app could pass for another. The person can always tell whose window it is |
| An app that does not answer when its window is closed (#97) | **Stopped at the second try, if it has not fetched the first request after 2 s** | Over stopping it at once, and over a question. A slow app gets time, and a stuck one can be got rid of |
| When no desktop runs (#97) | **The console is back after 10 s** | Over an empty screen: somebody has to be able to repair the machine |
| How a person knows a trusted prompt on the desktop (#98) | **It covers the whole screen with the bar, which no app can** | Over a picture or word that the owner chose: that has to be set up first, and is easily overlooked when it is missing |
| A trusted prompt that has just come (#98) | **Takes no answer for its first second, and "Don't allow" is chosen** | Whoever types or clicks when it comes has not read it |
| When the screen is locked (#98) | **With a PIN set also at every start, and until the settings were read** | Over locking only when asked: a Display that crashed, or a restart, would open it. Without a system volume it is open after 10 s, as nothing of the owner's is there then |
| What the hash of the PIN costs (#98) | **Argon2id with 32 MiB, 6 passes and 4 lanes; kept with the hash** | RFC 9106 names 64 MiB and 3 passes for little memory. Display's memory is set aside all the time, and with 64 MiB a machine with 1 GiB had no room for drivers and apps (#215). Half the memory and twice the passes cost the same time |
| Who installs apps in a window (#98) | **`Software`, a program of its own with Package as an administrator and the one directory where `fetch` leaves files** | Over the desktop, which would then hold that right too, and over an app, which cannot have it |
| Who enforces a permission (#213) | **Whoever hands out what it is about, which is ApiNative; Permissions only knows and asks** | Permissions then holds none of what it decides about, and stays small. |
| How long a permission is kept without use (#213) | **90 days, by the day of the last use; not for those given on installation** | The owner's "some months". Those given on installation were never asked for, so there is nothing to ask again. |
| Permissions that cannot be read (#213) | **An app gets nothing new that the owner can refuse, and keeps what it has until they can be read again** | Taking all away would end every app whenever Permissions is started again. |
| Background work, starting other apps, hardware (#213) | **No permission yet** | No app can do any of it today. Each comes with its feature, as one more line of the list. |
| How large a program's quota is (#215) | **The most that was measured over all integration tests on three architectures, and about half as much again** | A quota is set aside in full when the program starts. Guessed ones left room for one or two apps on a machine with 1 GiB. Replaced for memory by #257. |
| Whether more may be promised than there is (#215) | **No** | A program could then fail at any time for memory that it was promised, which the quotas are there to prevent. Replaced by #257. |
| Who sees what programs use (#215) | **The shell, with a badge at Process that allows only that** | What another program is and does is nothing an app has to know. |
| Whether picking a file needs a permission (#186) | **No, only `gui`: the person's choice is the consent, each time** | A second question about the same thing teaches people to say yes. |
| What Picker itself can reach (#186) | **All but `/System`, `/Apps` and `/Data`, enforced by FileSystem** | A mistake in the dialog then cannot give away settings, logs or the data of other apps. |
| When the file dialog gets the keys (#186) | **Only over the window of the app that asked, which gets them back; and it takes none for the first 0.7 s** | An app in the background could otherwise take what somebody is typing elsewhere, or have it pick something. |
| How an app with windows waits (#218) | **Events and `App.Run`, all on one thread; an idle app is not woken** | The owner's choice, over a loop that each app writes. One thread needs no locks in apps, and `Post` and `RunInBackground` cover the rest. |
| What the permission to open windows is called (#219) | **`gui`** | "Windows" as a feature of an operating system reads as Microsoft's trademark. |
| Who starts Files, Settings and Software (#99) | **Init, when the desktop asks for one; they end with their window** | They need rights that no app can have, and a quota that is set aside in full for a program that is not open would be lost to others. |
| Which settings the Settings program reaches (#99) | **A fixed list that Config checks: keymap, mouse speed, minutes until the lock** | A mistake in it then cannot read the PIN's hash or change anything of the network. |
| Who starts a Terminal's shell (#99) | **Init, with an endpoint made for that window; Terminal gets none of the shell's rights** | A mistake in what draws text then gives nobody the rights of an administrator. A new endpoint each time keeps apps of a closed window out of the next one. |
| Which console an app writes to (#99) | **That of the shell that started it, which ApiNative knows by the shell's badge** | The shell could name one itself, but then it could name any. |
| `Vector256` for drawing (#100) | **Not for now** | Measured: it saves 0.4 ms of a full-HD frame that is translucent all over, and needs each loop compiled twice and a choice at run time. |
| Whether an app gets the network without a question (#223) | **No: this machine, the local network, the internet and listening are each off until the owner allows them, one question for each** | The owner's choice (2026-12-30), in place of giving the first three on installation (#213). An app has to cope with what it does not get. |
| When it is asked (#223) | **When the app opens the network, about what it wants then, or about all in its manifest** | An app that fetches a page needs one answer and not three. |
| What answers the prompt in text mode (#224) | **A whole line that is an answer, begun a second or more after the question** | A command that somebody is typing must not allow anything. |
| Which CPUs can be turned off (#101) | **All but the one that booted** | It takes every device's interrupts, on all three architectures. |
| A thread that may run only on CPUs that are off (#101) | **It runs on any other until one of them is back** | Nothing has to be refused, and no thread stands still. |
| Who turns a CPU off (#101) | **Power takes the request, Init makes the call** | As for turning the machine off (#79): Power holds no hardware. |
| What an app can do with files (#227) | **Read its own always; write its own, read what apps share and write what apps share each only with a line in its manifest** | The owner's choice (2026-12-30). |
| Which of these are asked about (#227) | **The two about the shared directory; writing its own files is given on installation and can be switched off** | As #213 and #223 have it: an app harms nobody with files of its own, and the shared ones are other apps' too. |
| What apps share (#227) | **One directory, `/Shared`, without owners of single files** | FAT32 has no owners to keep. The question says that an app can change and delete the files of others. |
| Who applies the power profile (#102) | **Power decides and keeps it as a setting, Init makes the kernel call** | As for CPUs that go (#101): Power holds no hardware. |
| Which idle states are used (#102) | **Those that keep the CPU's registers and its timer** | A thread that waits has no way back from the others. Suspend (#109) builds one for a whole machine. |
| What picks a CPU's speed on x64 (#102) | **The CPU itself (HWP, CPPC), over its whole range; the profile only says what it prefers** | It sees its load far sooner than a kernel that is told of it by timers. |
| Who says that a device is idle (#234) | **Its driver, or for USB the controller's** | Only the driver sees every request. Power would have to be told of each. |
| Which USB devices sleep (#234) | **Disks on the controller's own ports, after 10 s** | Longer than what was written is kept back. The others would have to wake the machine, which many do badly. |
| Where SATA link power and ASPM are written (#234) | **On real PCs (M17)** | QEMU has neither, and both are known for lost disks. |
| Which shell commands are apps (#228) | **`ls`, `cat`, `cp`, `mv`, `rm`, `append`, `mkdir` and `ping`; what needs the owner's rights stays in the shell** | The owner's choice (2026-12-30). |
| How a command gets files (#228) | **The shell names one path or two, each with its rights, whether something is there or not; the command works on those and reaches nothing else** | An open directory would give `rm` everything beside the file. |
| How `ping` is allowed (#228) | **As for any app: the network permissions that there are, asked for once each** | Who may send a message to a machine learns no less than with a ping, so another permission would guard nothing. |
| What a typed word starts (#228) | **A command of the shell, else a program of the system, else an installed app; no app is installed under the name of a program of the system** | Nothing that is installed can take the place of what the owner means. |
| What counts as an app (#228) | **A program in its own directory in `/Apps`, called what the app is called** | The owner's choice (2026-12-30). A file in `/Data` or `/Shared` is one, whatever is in it. |
| Who carries out a suspension (#109) | **Power takes the request, Init does it** | As for turning the machine off (#79) and for CPUs (#101): Power holds no hardware. |
| What apps are told of a sleep (#109) | **Nothing** | Their threads stop with the CPUs and go on. A question to each app would let any of them hold up the machine. |
| A driver that cannot go on after a sleep (#109) | **It is started again, as after a crash** | What needs its device has to deal with that already, and nobody has to write the other half before the first driver works. |
| A device that may have been swapped during a sleep (#109) | **It is another one unless it proves to be the same; for a card or stick that takes the first blocks of the medium and of each partition** | A reader does not know which card it has, and what was meant for the old one would destroy the new one. |
| When the screen is locked for a sleep (#109) | **Before it, if there is a PIN; the machine stays awake if that fails** | Whoever wakes a machine is not always who had it sleep. |
| Which NVMe drives are turned off while idle (#109) | **Those without power states of their own that keep their configuration in D3, after 30 s** | A drive does it better by itself, and a driver that takes over must find what the bus gave the device. |
| Where a process's memory is on a machine with several nodes (#103) | **On one home node, picked when it is made; its threads run there while there is room** | Memory where each thread first touches it would need pages that are given on touch, which the kernel has not. |
| A full node or a busy one (#103) | **The nearest other is used; nothing fails and no CPU idles for the sake of being near** | Far memory is slower. None at all is worse. |
| Loads on different nodes (#103) | **May differ by a quarter before a thread moves** | It leaves its memory behind. Within a node any difference still counts, which keeps the groups fair. |
| Speculation guards that cost speed (#113) | **On wherever the CPU needs them, with a barrier at every change of process and no switch to turn them off** | The safe default. A call to another process and back goes from 1.15 to 3.6 µs on a Zen 3. |
| CPUs that do not say whether Meltdown affects them (#113) | **Taken to be affected, except AMD's; on arm64 a warning, as no board in the plan has an affected core** | AMD says that its CPUs are not. |
| Where the kernel is at boot (#105) | **At a random place in the top 2 GiB, chosen by Limine (`kaslr: yes`), with the direct map at a random place too; at a fixed one only under a debugger** | Limine relocates the image already, so the kernel needs no code of its own for it. Which addresses the kernel's other areas have stays known. |
| Return addresses on arm64 (#105) | **Signed (PAC), in the kernel and in every program, from the same build that runs on CPUs without it; one key for the kernel and one for each address space** | The instructions are hints that older CPUs ignore. A key for each kernel thread would add little, since the stack pointer goes into the signature. |
| Shadow stacks on x64, BTI on arm64 (#105) | **CET is #242; no BTI** | QEMU offers no shadow stacks to a guest, so nothing could be run. The compiler marks no landing places for indirect branches. |
| The Secure Boot key (#106) | **RSA-2048, made beside the build key, its certificate enrolled by the owner; no shim and no signature of Microsoft's** | Firmware does not take the build key's P-384. A signature of Microsoft's needs a review of every release. |
| Which images are sealed (#106) | **Those for people, always, also for machines without Secure Boot; not the test images** | The safe default. An edited `limine.conf` then no longer starts, which is the point. |
| Signing the loader (#106) | **In C# in `dk-sign`: Authenticode, and the hash into Limine** | sbsign and Limine's own tool would be two more things to install, and neither runs on every host. |
| The kernel on a Raspberry Pi (#128) | **Inside `kernel8.img`, not beside it** | One file fewer for the firmware to load, and the two can never be of different builds. |
| The Raspberry Pi's serial console (#128) | **The PL011, which the shim takes from Bluetooth to the header's pins** | The kernel drives a PL011 already, and the mini-UART's speed changes with the VideoCore's clock. Nothing uses Bluetooth yet. |
| Where the shim's random numbers come from (#128) | **The firmware's `kaslr-seed`, which is then wiped, or else the chip's generator** | The kernel's address is random also where the firmware gives nothing, as in QEMU. |
| Errata 835769 and 843419 of the Cortex-A53 (#244) | **A tool of our own moves the instruction to a veneer after linking, in every arm64 image** | The .NET compiler avoids neither, and the linkers' own fixes do not see its code. One arm64 build serves every machine, and a veneer costs two branches. |
| Restart and off on a Raspberry Pi (#131) | **The kernel drives the BCM2835's watchdog, and no driver gets it** | The board has no PSCI. Restarting the machine is the kernel's to do, as on the others. |
| The VideoCore's mailbox (#131) | **No driver; the boot shim makes the calls that are needed** | Whoever has it can have the VideoCore write anywhere in memory, and its registers share a page with the interrupt controller's. |
| Who may use a Raspberry Pi's pins (#131) | **The system's own programs, for now the shell** | Pins drive what is plugged in. For apps that takes a permission of its own, which the owner has not decided on. |
| The SD host's clock and data on a Raspberry Pi (#133) | **A divider for the fastest core clock, and the CPU moves the data** | Only the mailbox knows the real clock, and a card may always be slower. DMA would need the chip's DMA controller, which can write to all of memory. |
| Which volume the system is on, on a Raspberry Pi (#133) | **The command line names it: `dk.system=<GUID>`** | The firmware's card has no GPT, and the system may be on another disk. Limine knows where it started the kernel from; the shim cannot. |
| The core clock of a Raspberry Pi (#129) | **Fixed at its highest, 400 MHz, by `config.txt`** | The SD card's clock is divided from it, and the kernel's driver cannot ask what it is. |
| USB code for two kinds of controller (#132) | **One copy, in `Bus/Shared/Host`, behind `IUsbController`** | It checks what devices and class drivers may do. Two copies would have to be kept safe twice. |
| DMA for devices of a device tree (#132) | **A grant for those whose bus has `dma-ranges`, under numbers that PCI does not have** | Device gives it only to a driver whose manifest asks for DMA. These boards have no IOMMU, so their signature is what vouches for such drivers. |
| Power for the USB controller of a Raspberry Pi (#132) | **The boot shim has it switched on** | Only the mailbox can, and no driver gets that (#131). |
| `usb-hub` and `usb-storage` (#132) | **In the initrd** | The system's volume may be on a USB drive, and its drivers cannot come from there. |
| The MAC address of a Raspberry Pi's network chip (#134) | **From the firmware's device tree, handed down to the device on the board's own port only** | The boards have no EEPROM for it. An adapter of the same kind that somebody plugs in must not get the same address. |
| MAC addresses in logs (#245) | **In none** | One tells a machine from all others for as long as it lives, and logs are sent to strangers. |
| `xhci` (#136) | **In the initrd** | A system that was started from a USB stick could not mount its own volume, and had only a shell. |
| Drivers in the initrd (#136) | **Only those for hardware that the architecture can have** | Each MiB there takes four or five from apps, since several services hold a copy. The limit of 128 MiB for apps stays. |
| How many CPUs a program sees (#229) | **Those that were on when it first asked, and the number stays; no permission** | As in .NET, so that what is sized by it still fits. A program could find the number out with threads and a clock. |
| How threads allocate without waiting (#230) | **Free blocks of its own for each thread, up to 1 KiB each and 60 KiB together; a thread says in its record when it is in the middle of `new`** | Measured with four threads on four CPUs: 62,000 objects in a millisecond, not 3,300. 32 threads still fit into 16 MiB, and a collection can stop a thread anywhere. |
| How `float` and `double` become text (#121) | **Exact whole-number arithmetic in both directions, without tables** | Ryu or Grisu would be faster, but need about 10 KiB of tables in each program or a second algorithm. It takes 0.8 µs for a number with 16 digits. Results are those of .NET, rules for halves and exponents included. |
| How exceptions work in programs (#120) | **The runtime unwinds by the image's own call frame data, in two passes as in .NET; the corlib names the exception and the user runtime throws it, where the kernel panics** | The order of `finally`, filters and handlers is that of .NET, and one file of cases proves it on both. The index for it costs 8 bytes for each method. Faults found by the CPU, such as null references, still end the program. |
| Debugging information of programs (#120) | **Stays on the developer's computer, in `out/<arch>/symbols`; the initrd has the programs without it** | It was more than half of each program, and every MiB in the initrd takes four or five from apps. Function names stay in, for backtraces. |
| Where tasks run (#231) | **A pool in the class library: one thread for each CPU, one more for each that waits for a task, and the calling thread when there can be no more** | Nothing gets stuck at the thread limit of an app, and a loop inside a loop works. Measured: about 20 µs for a `Task.Run` with its `await`, and a loop 3.8 times as fast on four CPUs, emulated. |
| When a program ends (#231) | **With its last thread that is not the pool's, as in .NET; the exit code stays that of `Main`** | A program that leaves tasks behind must not stay for ever. Threads of `Thread.Start` keep it going, as before. |
| Waiting without a thread (#231) | **For time only; files, sockets and services hold a thread for now** | IPC calls block by design. Sockets and notifications that can be awaited are a task of their own. |
| Static constructors and threads (#250) | **Other threads wait until it has ended; one that would wait for itself goes on, as in .NET** | A parallel loop is often the first to use a class, on every CPU at once. |
| One busy thread more than CPUs (#232) | **They take turns at sharing a CPU, every 100 ms at most, within a NUMA node** | No single move makes the loads more equal, so balancing left some programs with half a CPU for ever and others with a whole one. A turn costs a cold cache ten times a second. |
| A lock that others take all the time (#232) | **Who has waited for 1 ms is given the lock directly** | A running thread that takes a free lock is the fast way and stays the usual one. Measured: the longest wait fell from 427 ms to 6 ms. |
| What fairness does not cover (#232) | **CPUs count as equally fast, and a service serves calls in the order in which they come** | There is nothing to measure different speeds with in QEMU. Weights stay at 32 for apps and 16 for services, which work on the time of their callers. |
| The thread that waits for what is awaited (#251) | **One of its own in the background, started with the first wait, and not the loop of `App`** | The loop can be busy with a handler for long, and what runs in the pool would stand still with it. An app that awaits nothing has no such thread. |
| What cancelling does to a call at a socket (#251) | **It ends the wait and throws, as in .NET; the socket stays as it is** | Receiving and accepting lose nothing. Part of what was being sent may have gone, which only the app can know what to do about: it closes the connection. |
| Where a new system goes (#166) | **Beside the other, as a second directory in the one boot partition; the two change places in one write of one sector** | The firmware starts `/EFI/BOOT` and nothing else, so what is there has to be whole at any moment. Two renames leave a moment without a loader. A second partition or an entry in the firmware's own memory would need each machine set up for it, and a disk could not be moved to another one. |
| Going back (#166) | **The owner does, in the boot menu or at the shell** | To do it alone the loader would have to count starts that failed, which Limine does not. |
| Kernels on the disk (#166) | **In `/EFI/dotOS/<version>`, no longer in `/boot`** | Package gets one directory for all that starts the machine, and one rule keeps everybody else from changing it. |
| Sending and receiving at once over TLS (#253) | **Allowed, with a lock around the connection's keys and queues that nobody holds while waiting** | With `await` both are easily under way together, and a rule against it would be broken without anybody noticing. Receiving does not wait for room to send its answer to new keys: both sides could then wait for each other. |
| What a memory quota is (#257, 2027-01-01, the owner) | **A ceiling for which nothing is set aside, and for services and drivers a guaranteed part. What is committed never passes what there is** | Setting every quota aside in full kept three times as much memory as programs used, and a board with 512 MiB had no shell. Ceilings that add up to more than the machine has replace "no more may be promised than there is" (#215). Memory that does not exist is still never handed out, and no program is ended to get some: the request fails. |
| What apps leave free (#257) | **48 MiB, and no app has a guarantee** | Otherwise an app could fill the memory, and the screen could not be unlocked (the hash takes 32 MiB) or a service that crashed not start again. |
| Machines with little memory (#256, #257, the owner) | **The same path as every other** | What is light enough for a small one is good for all. |
| The initrd (#257) | **Init hands it to Process and keeps only what it needs; Storage gets its copy from Process** | It was in memory four times over, 23 MiB each. |
| The kernel's reserve (#257) | **1/16 of the memory, at least 16 MiB; it was 1/8** | Measured while a program held all the memory it could get, on a machine with 1 GiB: about all of the reserve was still free, as what programs are charged covers what the kernel uses for them. |
| How VS Code starts GDB's adapter (#192) | **A small extension inside the repository, which VS Code installs for this folder only; all else is in `build/debug.sh`** | VS Code starts no adapter that an extension does not name. Nothing has to be published, and other editors start the script themselves. |
| What a debugger may write (#193) | **Any page that the process can read, through the kernel; never the caller's own process** | A breakpoint goes into code, which nobody may map writable. Every program may manage itself, so writing to itself would let one that was taken over change its own code. |
| Stepping where the CPU cannot, and through exclusive loops (#194) | **The debugger's library sets temporary breakpoints; the kernel only offers the CPU's own step** | riscv64 has none, and the decoder it takes reads a program's code, which is nothing for the kernel to do. |
| Who knows about the breakpoints in an app (#195) | **Debug alone; if it is lost, its app is ended, as before** | The app may be stopped or half-way through a step then. Process would have to keep a second list to save it, for a case that only a broken debugger makes. |
| A fault while a debugger is attached (#195) | **The whole app is suspended and the fault answered at once; what came is kept until GDB asks** | Held until GDB went on, it blocked the port, and no step of another thread could be reported. |
| How a line to the outside is told from another (#196) | **By the name that VIRTIO lets whoever sets up the machine give a port; an unnamed console is neither** | Their order depends on the machine. A name proves nothing about who is at the other end, so the owner is asked as before. |
| How `dk debug` gives an app to GDB (#197) | **It attaches, closes its connection and GDB connects to the same line, where Debug still holds the app** | No second port on the host that others could reach, and an editor's adapter needs no way of choosing an app. Code in memory is compared with the program file first, as wrong lines are worse than none. |
| How `dk package` stays true to `build.sh` (#198) | **Both use build/lib/programs.sh; an image is compiled again only when a hash of what it is made of, or of what makes it, differs** | Two ways to make a program would drift apart. Times of files say nothing after a checkout. |
| Where the devices of `dk run` are known (#199) | **In `dk`, as a short list of names that all work on every architecture; `run.sh` gets QEMU's arguments** | `--print` then shows all of it, and `run.sh` stays as it is for who wants anything else. A disk without a file is empty and temporary, so a driver's author needs to prepare none. |
| What a debug build of an app is (#200) | **.NET's `Debug` configuration, and ILC without `-O` for the whole program, by one option of `dk package`; its signed package says so** | The C# compiler or ILC alone leaves out half of the locals. Everybody who installs it sees what it is, and no repository takes it. |
| Who writes an app's manifest and where it is checked (#201) | **The build of its project writes it, and an analyser checks that file with the system's own source; `build.sh` and `package.sh` sign it as it is** | Two lists of the properties could drift apart, and so could two sets of rules. An error at a line of the project file is one that editors show. |
| Who starts an app for a debugger (#204) | **Debug asks ApiNative, and Process, which has the owner's answer, decides; the app is suspended before its first instruction** | Only so can a breakpoint in the first method be hit. The app goes through the same checks as any other, and a Debug that was taken over cannot start one without the yes. The question to the owner says so. |
| How an editor gets to an app (#204) | **The tasks before the debugger do all of it with `dk` and leave the app stopped on the line; the editor then starts a plain GDB** | One way for both adapters and every editor, and the questions to the owner are seen in a terminal, which an adapter does not have. |
| How GDB finds a driver or service (#205) | **A script in GDB stops where the kernel starts and ends a program, and loads its symbols there** | The kernel says nothing more than before about where programs are (#189), and the machine needs no help from inside. It works from the first instruction and after each restart. |
| Who ends a driver's machine (#205) | **The debugger, when it ends** | It starts stopped and waits for one, so that it is of no use to a second session. An app's machine goes on (#204). |
| Which programs an ordinary image has (#265) | **None of the tests'. They are in an initrd of their own, which only the images for tests have** | They took a third of the initrd, and so memory on every machine; and a test driver took the device of somebody who writes a driver for it. |
| What a crash report says about the place (#206) | **Its distance from the program's beginning and the program's build ID; `dk symbolize` on the developer's computer makes a line of it** | A report goes into files, and may be sent to somebody: where a program was says something about a machine, and nothing without its build. Debugging information in the system would take half as much memory again. |
| How `dk logs` gets to the log (#207) | **Over the debug line, by a question that names an event and a byte of it; Process gives Debug the right to read, after the owner's yes** | Debug reads an untrusted line, so that it cannot be the one to keep that right back. A question that can be repeated loses nothing on a bad line, and a second line with a service of its own would cost memory on each machine. |
| How a project's tests in QEMU answer the owner's questions (#208) | **`dk` types the answer at the serial console, as the owner does; no image answers by itself** | What no image can do cannot get into an ordinary one. |
| What a driver's tests in QEMU are (#208) | **A driver with the same code, which runs them when it is given the device** | No app reaches a driver's own interface. A way for tests would be one for every app. |
| How the build runs on macOS and Windows (#209) | **The same bash scripts, with the tools of Homebrew and MSYS2; riscv64 is left out there** | Each tool is in both. A second set of scripts would have to be kept the same as the first. The riscv64 JIT is built from source, for Linux only. |
