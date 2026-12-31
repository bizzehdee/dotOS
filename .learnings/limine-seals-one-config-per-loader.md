# With Secure Boot, Limine takes one limine.conf and needs a hash after every path

Established: 2026-12-31 (#106)

The hash of `limine.conf` goes into the 128 digits after `++CONFIG_B2SUM_SIGNATURE++` in `BOOT*.EFI`, before it is signed. From then
on, Secure Boot or not, any other `limine.conf` ends in a panic and the menu's editor is off. A path without `#<BLAKE2b>` is an error
only with Secure Boot on. `${ARCH}` cannot be used in a path with a hash, since each architecture's file has another; an entry for
each with `if_arch` can, and Limine hides the others.

Limine's panics about files are on the screen only, unless `serial: yes` is set. There each letter comes with cursor codes and the
line has no end.

edk2 hashes a PE file by its headers and sections, so a gap between sections would be left out: `Authenticode` refuses such a file.
In OVMF the variables can be written into the empty store offline (`FirmwareVariables`): PK, KEK, db and SecureBootEnable.

**Evidence:** Limine 12.11.3's `common/lib/config.c` and `common/lib/uri.c`; `SecureBootTests` on x64 and arm64; sbverify accepts the signature.

**Apply:** whatever changes a sealed image has to seal it again, or put the loaders of `out/esp` on it (`dk_fix_kernel_address`).
