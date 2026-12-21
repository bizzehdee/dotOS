# Every run of pages a program's heap maps is a capability

Established: 2026-12-21

The user runtime's page heap maps each run of pages as a memory object of its own, and each memory object is a capability
in the process's table. A program that allocates megabytes (reading files, hashing them) therefore uses many capability
slots, and the default quota from `ProgramOptions` is 64. Then an unrelated `CapDuplicate`, IPC receive or `Endpoint.Create`
fails with `QuotaExceeded`.

**Evidence:** #51. Device read every driver package's ELF to verify it; its first capability made while binding was at
slot 46 of 64 (a handle's low 24 bits are its slot), and its third bind failed `CapDuplicate` with `QuotaExceeded`. With 384
capabilities the same run passed. A child's quota is carved from its starter's, so asking for all of Process's 1,024 failed
to start Device at all.

**Apply:** give a program that allocates much memory a capability quota to match, within its starter's. When an unrelated
call fails with `QuotaExceeded`, count the process's capabilities before looking for a leak.
