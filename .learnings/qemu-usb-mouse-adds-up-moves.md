# QEMU's USB mouse adds up moves the guest has not fetched

Established: 2026-12-29 (#94)

A move sent with QMP's `input-send-event` is not a report of its own. `usb-mouse` adds it to what the guest has not asked for yet and hands over at
most 127 a report. After thirty moves of -120, one of +100 only made the rest of them smaller: the pointer stayed in the corner, and the last report said
-78 where the others said -127. It looked as if the move was lost.

- Wait until the earlier moves are used up (two seconds were enough on the slowest architecture) before one that goes the other way.
- Do not wait for the reports by their number: how many moves become one depends on the speed of the machine.
- The PS/2 mouse behaves otherwise: it has room for four packets (`DriverTests`).
- The release of a button is joined with a move that follows at once (2026-12-30, #97): the guest sees the button let go where the pointer went, not where it
  was. A click on a frame's button did nothing on riscv64, six times of six, and worked once the test waited for its effect. So look at the screen after a
  click before moving on.
