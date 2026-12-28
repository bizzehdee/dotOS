# A restricted network of QEMU drops UDP over IPv6, its own TFTP server's too

Established: 2026-12-28

With `-netdev user,restrict=on` QEMU 10.2.1 still gives a guest its router advertisements, neighbour answers and ping answers over IPv6, and TFTP
over IPv4. UDP over IPv6 gets no answer and no error, not even from the TFTP server that is part of the network. It looks as if the guest sent
bad packets.

**Evidence:** #88. `filter-dump` showed ten well-formed requests to `fd00:11::2` port 69, with right checksums, and nothing back. With
`restrict=off` and no other change the same requests were answered.

**Apply:** a test that needs UDP over IPv6 uses `restrict=off`, and then has to see to it itself that the guest talks to nobody outside. To look at
what a card sends and gets, add `-object filter-dump,id=f0,netdev=<id>,file=<file>.pcap`.
