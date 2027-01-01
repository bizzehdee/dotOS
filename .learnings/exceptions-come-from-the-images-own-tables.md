# How exceptions work, and what about them surprises

Established: 2027-01-01 (#120)

- ILC writes the tables for exceptions into every image without being asked: `.eh_frame` and `.dotnet_eh_table`. Only the index (`--eh-frame-hdr`) was missing.
- RyuJIT leaves null references, unboxing null and, on x64, division by zero to the CPU. No helper is called, so `catch` cannot see them: the process gets a fault. `throw null`,
  array bounds and casts do go through helpers.
- What the runtime provides for `throw` is called from both the kernel and the programs, and by the Raspberry Pi shim too, which links the corlib alone: a new symbol that the corlib
  imports needs a definition in all three (`Core/Rt`, `User/Runtime`, `Boot/PiShim/Entry.S`).
- The collector takes every word of a living frame for a reference. What a method kept in a `try` can stay alive in its `catch`. A test that runs out of memory and goes on has to fill
  the memory in a method of its own that is not inlined.
- A static constructor runs once in a process, so its cause is seen once. A test that repeats itself must not expect it again.

**Evidence:** `user-exceptions` on each architecture, `CallFrameTests`, and the disassembly of `(int)null` in `kernel-tests`.

**Apply:** when something "cannot be caught", look first whether the code calls a helper at all. To see what .NET does, add a case to `tests/UserPrograms/Shared/ExceptionCheck.cs`:
the host runs the same file.
