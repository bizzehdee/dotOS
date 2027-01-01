# Each copy of the initrd costs its size

Established: 2026-12-30 (#222)

The initrd is about 30 MiB, and it is in memory several times: the kernel's, Init's, Process's and Storage's. A memory object maps at most once and is moved, not
shared, when it is sent, so each holder needs a copy of its own. One more MiB in the initrd is four or five less for apps.

A copy is charged to Init until it is handed over. When two services that get one end together, Init holds two at once, and what it keeps for itself has to have
room for them. A fixed amount did until the initrd had grown by 1.3 MiB: Device then came back without drivers on riscv64, the largest of the three, and nowhere else.

**Apply:**
- Give a service the members that it reads (`ProgramArchive.CopyMembers`), not the whole archive.
- A quota that has room for the initrd is computed from `ProgramArchive.Bytes`.
- A boot-start driver for what only some architectures have goes into `driver_architectures` in `build/build.sh` (#136): the others then do without it. `xhci`
  alone had taken x64 below the limit.
- Programs only for tests are in the initrd, too. When `MemoryTests` fails after one was added, look here first.
