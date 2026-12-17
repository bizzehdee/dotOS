# A GICv2 without the Security Extensions acknowledges Group 1 only with AckCtl

Established: 2026-12-17

On a GICv2 without the Security Extensions (QEMU's arm `virt` with `gic-version=2` and the default
`secure=off`), `GICC_CTLR` has the Secure copy's layout. When the highest-priority pending interrupt
is in **Group 1** and `GICC_CTLR.AckCtl` (bit 2) is clear, a read of `GICC_IAR` returns **1022**
(spurious) instead of acknowledging it. The interrupt stays pending; a kernel that treats 1022 as
spurious and returns gets the same level-triggered interrupt again the moment it unmasks, so it never
gets past the wait. The tick still worked, because the timer PPI had been left in Group 0.

The kernel therefore leaves GICv2 SPIs in Group 0 (the reset value), signalled as IRQ because
`GICC_CTLR.FIQEn` is clear. On a GICv2 with the Security Extensions, Non-secure code cannot change
groups anyway (`GICD_IGROUPR` is RAZ/WI to it) and its `GICC_IAR` acknowledges Group 1 normally.
GICv3 is unaffected: it uses Group 1 through `ICC_IAR1_EL1`.

**Evidence:** on 2026-12-17 the serial-receive scenario hung after `serial-receive: waiting` on
`-machine virt,gic-version=2` (ACPI and `acpi=off`) and passed on GICv3; with `GICD_IGROUPR` left at
reset on GICv2, it received all three bytes on INTID 33. The `AckCtl` behaviour is in the GICv2
specification, IHI 0048B.b, `GICC_CTLR` (`research/local/arm-gic-v2-ihi0048bb/`, not committed).

**Apply:** read before changing interrupt groups or the GICv2 CPU interface's control bits.
