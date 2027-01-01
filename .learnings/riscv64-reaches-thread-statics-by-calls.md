# Only riscv64 calls helpers for thread statics

Established: 2027-01-01 (#249)

On x64 and arm64 ILC keeps thread statics behind a TLS slot, and a class's static constructor is checked separately. On riscv64 every access is a call:
`ThreadStatics.GetThreadStaticBaseForType`, or `ClassConstructorRunner.CheckStaticClassConstructionReturnThreadStaticBase` when the class also has a static constructor that ILC cannot
run at compile time. A mistake in either shows on riscv64 alone.

**Evidence:** the second one still refused, and `CancellationTokenSource` (a `[ThreadStatic]` field beside a static one that is made at run time) ended the program there only. Test:
`RuntimeTests.ThreadStaticsBesideAConstructor`.

**Apply:** run a change to thread statics or static constructors on riscv64, with both in one class.
