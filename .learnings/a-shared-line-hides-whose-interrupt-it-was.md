# Two devices in step on a shared line never see each other's interrupts

Established: 2026-12-23

Two `pci-serial-2x` cards on line 20, each interrupting again as soon as it was served, reported
200 interrupts each and none "of others", which looked like a line that was not shared (#65).

**Why.** The line is unmasked only once both holders have acknowledged. By then each card has raised its next interrupt, so
whoever is signalled always finds its own pending.

**How to apply.** To test sharing, let one device finish first and stay on the line: only then does it get interrupts that are not
its own. That also shows that its acknowledgements let the other go on.
