# Neither QEMU's TCG nor the development host gives x64 PCIDs

Established: 2026-12-17

QEMU 10.2.1's TCG does not implement PCID or INVPCID: `-cpu max` reports neither, and
`-cpu max,+pcid,+invpcid` only prints `warning: TCG doesn't support requested feature` for each. The
development host's CPU (AMD Ryzen 9 5950X) has INVPCID but no PCID (`/proc/cpuinfo`), so KVM with
`-accel kvm -cpu host` reports `PCID: absent` too. The kernel enables PCIDs only with both, so on every
machine available the x64 address spaces share ASID 0 and are flushed on each switch, and the PCID code path
(`X64Mmu.ActivateUser` with PCIDs, `dk_invpcid_single`) has not run.

KVM itself works for the x64 tests: `/dev/kvm` is readable and writable by the user, and `user-threads` passes
under `-accel kvm -cpu host` (with SMAP, PGE and INVPCID present).

**Evidence:** boots of `user-threads` on 2026-12-17 under TCG with and without `+pcid,+invpcid`, and under KVM.

**Apply:** treat the x64 PCID path as unverified until a host with PCID (most Intel CPUs since Westmere, AMD
since Zen 3 per vendor notes, though not this one) runs `user-threads` under KVM.
