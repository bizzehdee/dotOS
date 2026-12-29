# A guest test can play the whole network over a Unix socket

Established: 2026-12-29

QEMU's user network forwards the guest's DNS questions to the host's resolver, so a test that looks up a name would send it outside. The
DNS server cannot be pointed at a test's port: QEMU has no option for that, and refuses its host address as the server. It also names no time server.

**Instead:** `-netdev stream,id=net0,server=off,addr.type=unix,addr.path=<socket>` connects to a socket on which the test listens. Each frame
comes and goes behind its length, four bytes with the highest first. It needs no privileges and nothing leaves the machine. The test has to answer ARP
and DHCP itself, and can leave UDP checksums over IPv4 at 0.

**Apply:** use `PlayedNetwork` (`tests/Integration/Infrastructure`) when a test has to decide what a server says, or see that nobody else is
asked.
