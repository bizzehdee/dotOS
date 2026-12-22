# ACPICA's test suite is a reference only beside ACPICA's own results

Established: 2026-12-22

`tests/aslts` cannot be run as "every check must pass". ACPICA's own `acpiexec` fails more than a quarter of the module runs (340 of 1,184), many
modules need the devices and tables `acpiexec` imitates, and current `iasl` refuses half of the sources because of rules
newer than the suite. The useful question is, for each check, whether ACPICA passed it and we do not.

**Evidence:** `acpiexec` 20251212 on the suite of 20260930. Without `-cr`, `-vw 6022,6141,6142,6152,6163`, 168 of 335
modules make no table, among them nearly all that test regions, references and exceptions. With them those compile. The
first run then showed 450 differences in 7,682 checks: some were real faults in the interpreter, others the
test's own machine (no DSDT for `DataTableRegion`, no SSDT, stalls that took no time).

**Apply:** compare the `:CTST:` lines, which each test prints at its end; the `:STST:` summary is lost when a module
stops early. Before changing the interpreter for a difference, read ACPICA's source for the rule: one failed check often
comes from an earlier error that the suite counted. Keep the list of known differences exact (`AmlConformanceTests`).
