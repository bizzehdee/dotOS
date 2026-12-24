# UEFI firmware repairs a damaged GPT before the system starts

Established: 2026-12-24

edk2 rewrites a GPT header that fails its checksum from the other copy, on every disk it can write to. A test that damages one finds
it whole again in the guest, and changed in the image file. With the disk read-only the damage stays.

QEMU's NVMe device does not tell the guest that a namespace's drive is read-only; its virtio-blk device does.

**Evidence:** #71. One byte of the header's checksum was changed in an image, and OVMF booted for 25 s with that disk alone: the byte in the
file was right again. In `VolumeTests` the guest saw the damage only once the disk was read-only.

**Apply:** give such a disk to the guest with `readonly=on`, on virtio-blk.
