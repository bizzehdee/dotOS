# Waking a waiter is not giving it the lock

Established: 2027-01-01 (#232)

With a futex mutex whoever runs takes a free lock, and the woken thread comes too late. Four threads that wanted one lock all the time (50 µs each) got it between 4,124 and 12,435 times in
2 s, and one waited 427 ms. That futexes wake in the order of arrival changed nothing about it. With a direct hand-over to one that has waited for 1 ms, all get it about equally often and
wait 6 ms at most.

Two mistakes in the first version were found on paper, and confirmed by going through every interleaving of four threads (88,502 states): after freeing the lock, the thread that asked may
have come and gone before `Exit` looks again; and the one that is given the lock must mark it as contended, or others sleep for ever. The second needs four threads to show; with three the search found nothing.

**Apply:** check a change to `Lock` with such a search, of at least four threads, and make sure that the search finds a mistake put in on purpose.
