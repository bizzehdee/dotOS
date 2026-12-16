# Concurrent first runs of a file-based app collide

Established: 2026-12-16

`dotnet run --file X.cs` compiles the app into a per-file cache under the SDK's runfile directory.
When several processes run the same file before it has been compiled, they compile it together in
that one directory, and some fail ("The process cannot access the file …/build-success.cache
because it is being used by another process", or `CS2001` for a half-written source list). Once the
app is compiled, concurrent runs are fine.

**Evidence:** four simultaneous cold runs of `build/tools/FindFirmware.cs` in a fresh clone on
2026-12-16: two exited 1. The integration tests failed the same way, since several boot and GDB
tests each start `run.sh`. The working copy never showed it, because the app was already compiled.

**Apply:** `build.sh` compiles `build/tools/*.cs` once (`dotnet build <file>`), and scripts that
may run concurrently use `dotnet run --no-build --file`. Check new tooling from a clean clone,
not only from a working copy whose caches are warm.
