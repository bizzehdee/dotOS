# ILC devirtualises calls a probe means to keep virtual

Established: 2026-12-16

ILC compiles the whole program, so it knows every implementer of an interface and every
override of a virtual method. With `-O` it turns a call into a type test and a direct call
whenever the set is small, even through a local variable. In the runtime helper probe an
interface with two implementers produced no `RhpInterfaceDispatch` reference at all. The
helper appeared only once the interface had five unrelated implementers and the object came
from a `[MethodImpl(NoInlining)]` factory.

**Evidence:** `out/x64/probe/probe.o` before and after that change on 2026-12-16
(`objdump -dr`): first a compare against the `Tape` MethodTable, then
`lea __DispatchCell_…(%rip),%r11; call RhpInterfaceDispatch`.

**Apply:** a probe or test that must exercise a dispatch helper needs enough implementers,
and an opaque source for the object, that ILC cannot see the concrete type. After an
ILCompiler upgrade, check that the probe still references every helper in
`build/ilc-native-symbols/`; `RequiredSymbolsTests` reports any that disappear.
