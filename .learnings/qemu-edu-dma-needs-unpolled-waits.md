# QEMU's edu device: unpolled DMA waits, and a factorial status that clears early

Established: 2026-12-19

QEMU's `edu` test device (hw/misc/edu.c, QEMU 10.2) starts a DMA on a timer 100 ms of the virtual clock after the command
write, and its DMA engine reaches only 28 bits of address unless `dma_mask` is set. Two things follow for a test:

- Give it `-device edu,dma_mask=0xffffffffffffffff`, or a buffer above 256 MiB is silently clamped.
- Do not poll it often. With the command register read every 1 ms or every 10 ms (sleeping between reads), the run bit
  stayed set for 3 s in every run. With one 1 s sleep, or reads 300 ms apart, the DMA finished in every run.

Why polling stops it is not known: edu's source does not touch the timer on a read. The observation held on x64, arm64 and
riscv64.

**Evidence:** #54. x64 `hardware` runs with 1 ms waits (3 runs) and 10 ms waits (1 run) all printed "edu's DMA never
finished" with the command reading 1; a single 1,000 ms sleep and later 300 ms looks passed in every run on all three
architectures.

**Apply:** wait for an edu DMA in sleeps of about 300 ms between reads; do not shorten them to speed a test up.

The factorial unit misleads too. On QEMU 10.2.1 (Debian 1:10.2.1+ds-1ubuntu3.4), status bit 0 ("computing") read 1 right
after writing 0x08 and 0 on the next read, while 0x08 still held the input, in 198 of 200 tries. The result was there
20 ms later. edu's v10.2.0 source sets the result before clearing the bit, so the cause is not known.

**Evidence:** #54. A 200-round x64 measurement, run twice, gave 198 anomalies each time; the test's first factorial
check failed in the full suite while waiting on the status bit.

**Apply:** wait for edu's factorial register to hold the result, not for the status bit.
