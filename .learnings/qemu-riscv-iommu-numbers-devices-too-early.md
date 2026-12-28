# QEMU's RISC-V IOMMU gives a card behind a port the wrong number

Established: 2026-12-28

QEMU 10.2.1 takes a device's requester ID for the RISC-V IOMMU when the device is made (`riscv_iommu_find_as`, which has a FIXME on it). A card that is behind a
`pcie-root-port` from the start is made before the guest gives the port's bus a number. So it is `00:00.0` to the IOMMU for good, and all its DMA is refused:
`iommu: device 00:00.0 was refused reading`. One that is plugged in later is right, as are cards on bus 0. x64 and arm64 are not affected.

In a test: plug it in through QMP after `pci` has said that the port is empty.

**Evidence:** `NetCardTests` on riscv64 with an IOMMU (#87): nothing was sent with the card there from the start, everything with it plugged in later; QEMU's source at v10.2.1, `hw/riscv/riscv-iommu.c`.
