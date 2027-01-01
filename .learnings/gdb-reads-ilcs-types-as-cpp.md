# GDB reads ILC's types as C++, and that is enough to know every object

Established: 2027-01-01 (#191)

- Every type with a method table has a symbol `_ZTV<length><name>`, and a boxed value's is `Boxed_<name>`. So the first word of an object and
  `info symbol` give its real type, also for what is declared as `object`. GDB prints that symbol as `vtable for <name>`, as it demangles it.
- A field or parameter of a class type is a C++ reference (`class String &`), never a pointer. A null one is a reference to address 0, which GDB
  itself cannot print.
- `Int32` and its like exist as classes without fields. For the value of a boxed number take GDB's own integer type.
- Assembly, namespace and type are joined by single underscores, type arguments by double ones, and `System___Canon` has a double one of its own.
- The struct fields are in DWARF in the order of the source and not of memory. Take the offsets from `bitpos`.
- `*(T*)0` fails in GDB before a pretty-printer is asked: to test a null or a wild reference, put it in an array.

**Evidence:** `tools/gdb/dotos.py` and `GdbPrettyPrinterTests`, GDB 17.1, all three architectures.

**Apply:** read before changing `tools/gdb/dotos.py`, or when a change to the corlib's `List`, `Dictionary`, `Span` or `Nullable` renames a field: the
script uses `_items`, `_size`, `_entries`, `_count`, `_freeCount`, `_reference`, `_length`, `hasValue` and `value`.
