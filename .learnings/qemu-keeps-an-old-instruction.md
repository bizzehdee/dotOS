# QEMU may keep an instruction that was overwritten while it ran

Established: 2027-01-02 (#259)

- **What happens:** one guest CPU overwrites code that another is running, as a debugger does with a breakpoint. The other may go on with the
  old instruction for as long as it stays in that code, although memory holds the new one and the kernel has done all that the architecture
  asks for. Writing the same bytes again ends it.
- **Where:** QEMU 10.2.1 with TCG and a host thread for each guest CPU, arm64 and riscv64 guests: 2 to 21 of 120 writes. Not seen on x64, in
  120 writes each with 1, 2 and 4 CPUs, nor with `-accel tcg,thread=single` in 360. TCG has no instruction cache that a guest could forget to clean.
- **Likely cause:** QEMU drops its translation before the store lands, and the other CPU translates the old bytes again in between. This is
  inferred from the above, not read in QEMU's source.
- **What to do:** stop the threads first, as the Debug subsystem does. A test that changes running code writes it twice. Do not look for the
  fault in the kernel's cache maintenance before trying `thread=single`.
- **Related trap:** system call 5, `Sleep`, is only reserved, and returns an error at once. A test that ignored it had no pause at all. Use
  `Thread.Sleep`.
