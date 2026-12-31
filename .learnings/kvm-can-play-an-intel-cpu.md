# KVM on an AMD host can play an Intel CPU that Meltdown affects

Established: 2026-12-31 (#113)

`-accel kvm -cpu host,vendor=GenuineIntel,-rdctl-no` makes the kernel isolate programs on the host's real MMU and TLB, much faster than the emulator. The emulator's way is `-cpu max,vendor=GenuineIntel`. Without
`-rdctl-no` KVM reports RDCL_NO, as the host is not affected. Neither has PCIDs here ([qemu-tcg-has-no-pcid.md](qemu-tcg-has-no-pcid.md)).

To measure, add `migratable=no,+invtsc`. Without an invariant TSC the kernel's clock is the HPET, each reading of which leaves the guest: an IPC round trip took 28 µs instead of 1.15.
Leaving out `ibpb`, `ibrs` or `spec-ctrl` (`-cpu host,-ibpb`) shows what each guard costs.

**Apply:** test page tables, traps and TLB invalidation this way as well, and never measure under KVM without the TSC.
