/* arm64 instructions the C# HAL calls through [RuntimeImport]. AAPCS64 calling convention. */

    .text

/* uint dk_mmio_read32(nuint address): one 32-bit device load, never merged or reordered by the JIT. */
    .global dk_mmio_read32
    .type dk_mmio_read32, @function
dk_mmio_read32:
    ldr w0, [x0]
    ret
    .size dk_mmio_read32, . - dk_mmio_read32

/* void dk_mmio_write32(nuint address, uint value) */
    .global dk_mmio_write32
    .type dk_mmio_write32, @function
dk_mmio_write32:
    str w1, [x0]
    ret
    .size dk_mmio_write32, . - dk_mmio_write32

/* void dk_halt_forever(void): wait for interrupts (all masked) forever; never returns. */
    .global dk_halt_forever
    .type dk_halt_forever, @function
dk_halt_forever:
1:  wfi
    b 1b
    .size dk_halt_forever, . - dk_halt_forever
