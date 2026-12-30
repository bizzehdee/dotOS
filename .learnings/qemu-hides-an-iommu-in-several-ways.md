---
name: qemu-hides-an-iommu-in-several-ways
description: QEMU 10.2.1's machines with an IOMMU have traps that look like kernel bugs; read before testing with one, or when a device's DMA is refused, or not refused, against expectation.
---

# QEMU hides an IOMMU in several ways

- **riscv64, `-device ramfb`:** with it, `-machine virt,iommu-sys=on` makes the IOMMU but leaves its node and `iommu-map` out of the
  device tree. The kernel then says that there is none, while all DMA is refused.
- **riscv64, firmware:** the IOMMU starts by refusing everything, and edk2 cannot program it. Firmware hangs on NVMe, AHCI and virtio
  disks. `-global riscv-iommu.off=off` starts it open.
- **virtio, everywhere:** a virtio device goes past the IOMMU unless it has `iommu_platform=on`, and then its driver has to accept
  `VIRTIO_F_ACCESS_PLATFORM` (bit 33).
- **AMD, `amd-iommu`:** without `dma-remap=on`, which is off by default, it lets every access through, whatever the tables say.
- **AMD, entries:** it looks at a device's entry again only when that device is named in `INVALIDATE_DEVTAB_ENTRY`. After
  `INVALIDATE_IOMMU_ALL` alone, a device still reaches everything. An entry that is valid with paging mode 0 is taken as "no
  translation" even when it allows neither reading nor writing; one without the translation bit refuses, as on hardware.
- **AMD, the log:** the address in an event is always 0, because the code shifts a 64-bit mask by 64. Refusals of an entry without the
  translation bit are not logged at all, which hardware does.

`build/run.sh --iommu`, `--amd-iommu` and `Iommu.Device` in the integration tests see to what can be set.

**Evidence:** #73, QEMU 10.2.1 (Debian 1:10.2.1+ds-1ubuntu3.4). The tree in guest memory had no node before any firmware ran, and
dumping it with one QEMU argument added at a time named `ramfb`. The firmware hang stopped with the `off` property alone. For AMD: the
`dma` scenario failed until the entries and the property were changed together, and `hw/i386/amd_iommu.c` of v10.2.1 explains each point.

**Apply:** use `--iommu` or `--amd-iommu`, not `-machine` by hand. A killed driver's disk being refused is expected: that is what the IOMMU is for.
