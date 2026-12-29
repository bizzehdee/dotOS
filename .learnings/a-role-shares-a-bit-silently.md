# Two roles can take the same bit without a word

Established: 2026-12-29 (#90)

`ServiceRoles` in `src/User/Interfaces/InputTypes.cs` are bits of a badge, and `Network` stands below a comment some lines after the others, out of
sight of who adds one at the end of the numbered list. The first version of `AppNetwork` took the same bit, 55. Everything compiled and worked:
ApiNative simply had full access to the network as well.

- `HostApiTests.EachRoleIsABitOfItsOwn` fails now when that happens.
- A test of a new role has to check what it does **not** allow, not only what it does. That is what found it.
