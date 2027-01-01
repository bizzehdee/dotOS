# A notification wakes one waiter, and gives it every bit

Established: 2027-01-01 (#252)

`NotifySignal` with waiters queued hands the whole word to the first of them. A second thread that waits for another bit hears nothing. `TcpSocket` allowed one thread to send while another receives, and both
waited at the socket's notification: the one that received took "there is room again", found nothing and slept on, and the one that sent waited for ever. The fake notification of the host tests wakes all of its waiters, but the
first one takes the bits, so it shows the same.

Signalling again after each wake-up is no cure: two threads that wait then wake each other for ever. `SocketEvents` counts what happened, and passes a signal on only while another waiter has not seen that count.

**Apply:** one thread for each notification. Where there have to be two, use `SocketEvents`' way, and test with both waiting, started in either order.
