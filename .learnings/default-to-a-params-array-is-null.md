# Passing `default` to a `params T[]` parameter passes a null array

Established: 2026-12-21

With `void F(params Endpoint[] extras)`, the call `F(default)` binds `default` to the array parameter itself, not to one
element, so `extras` is null. In the user runtime that is a null read at offset 8, the array's length, and the process
dies, with no exception to catch.

**Evidence:** #60. Init's `StartService(process, "time", endpoint, default)` faulted Init (`read of 0x8`) once
`StartService` took `params Endpoint[]`.

**Apply:** don't pass `default` for a params argument; leave the argument out. Guard a params array with `??=` when
callers may pass null.
