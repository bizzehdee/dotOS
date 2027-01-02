# dotOS debugging

Debug [dotOS](https://github.com/bizzehdee/dotOS) apps, drivers, services and the kernel from their C# source, with GDB.

Projects made from the dotOS templates are set up for it: open the folder, set a breakpoint and press F5. That starts a machine in QEMU, installs your program and stops at the breakpoint.

You need a dotOS checkout, with `DOTOS_ROOT` pointing at it, and a GDB for every architecture: `gdb-multiarch` on Debian and Ubuntu, `gdb` elsewhere. `dotnet dk doctor` tells you what's missing.

The [debugging guide](https://github.com/bizzehdee/dotOS/wiki/Debugging) has the details.
