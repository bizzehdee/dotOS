# Firmware devices that QEMU lacks can come from a table the test adds

Established: 2026-12-24

- `-acpitable file=<table>` gives the guest one more SSDT, so a test can have any device that only the firmware's code knows: a
  battery, an adapter, a lid, a thermal zone, a fan with a power resource. QEMU 10.2.1 has no battery device of its own.
- No outside event is needed to make such a device change. A method that the system calls from time to time, such as `_TMP`, can
  count its calls, change the state that the others report, and `Notify` them.
- The ACPI subsystem logs 64 lines a minute. A table that notifies several devices every few seconds could use
  them up, and a test would miss lines it waits for; the one here changes every eight seconds.
- To check such a table, disassemble it with `iasl -d` and compile the result. `iasl` 20251212 refuses a `_BIX` whose revision is
  written `Zero`, as its own disassembler writes it; `0x00` passes. After an error it deletes the `.aml` file that it was given.

**Evidence:** #67, `PowerDriverTests`.

**Apply:** use it for the next driver of a firmware device, such as the backlight, and keep a copy of the table before running `iasl`.
