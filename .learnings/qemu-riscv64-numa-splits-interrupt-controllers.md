# QEMU's riscv64 virt gives each NUMA node its own interrupt controller

Established: 2026-12-17

With `-numa` on `qemu-system-riscv64 -machine virt`, every node gets its own PLIC (or APLIC, and its own
CLINT/ACLINT), each listing only its own harts in `interrupts-extended`. The boot hart need not be on node
0's controller. `RiscV64Irq` used to take the first `sifive,plic-1.0.0` node, found no S-mode context for the
boot hart there, and reported `interrupts: not available`, so no other hart was started. It now searches
every PLIC, as it already did for APLIC domains. The UART stays on node 0's controller, so with the boot
hart on another node the console's receive interrupt is unreachable from the chosen controller.

QEMU's riscv64 `virt` also ignores `-smp` sockets, cores and threads: its `cpu-map` has one cluster per NUMA
node and one core per hart.

**Evidence:** the `topology` scenario with `-smp 8` and two `-numa` nodes on 2026-12-17: before the change,
`interrupts: not available` and only the boot hart described; after, 8 CPUs online and
`topology: 1 package, 8 cores, 8 threads, 2 nodes`. QEMU's `hw/riscv/virt.c` (`https://github.com/qemu/qemu/blob/v10.2.1/hw/riscv/virt.c`).

**Apply:** read before changing riscv64 controller discovery or testing riscv64 with `-numa`.
