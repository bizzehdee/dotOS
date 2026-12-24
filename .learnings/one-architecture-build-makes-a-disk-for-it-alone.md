# The disk images hold only the architectures of the last build

Established: 2026-12-24

- `build/build.sh --arch arm64` writes `out/disk*.img` with the arm64 kernel only. A later `--arch x64` replaces those images, and an
  arm64 guest then stops in UEFI with `BdsDxe: failed to load Boot0002 ... Not Found` and `No bootable option or device was found`.
- Two such builds side by side look fine (both end with 0), and the one that ends last wins.

**Evidence:** #69. The same guest failed with and without the options under suspicion, and booted after `--arch all`.

**Apply:** before testing on more than one architecture, build once with `--arch all`. Do not run two builds at the same time.
