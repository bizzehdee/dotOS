using System.Runtime.CompilerServices;
using DotKernel.Core.Debug;
using Xunit;
using KernelSpinLock = DotKernel.Core.Sync.SpinLock;

namespace DotKernel.Tests.Host;

/// <summary>
/// The kernel's ticket lock (src/Kernel/Core/Sync/SpinLock.cs) with host threads standing in for CPUs:
/// mutual exclusion, first-come first-served order, TryAcquire, the 2³² wrap, and interrupt state. The
/// host is x64, so these cannot show weak-ordering bugs; the integration project's code-generation check
/// pins the instructions that prevent them.
/// </summary>
public sealed class SpinLockTests
{
    private const int Threads = 8;
    private const int IncrementsPerThread = 100_000;

    [Fact]
    public void OnlyOneHolderAtATime()
    {
        var shared = new Shared();
        var overlaps = 0;
        RunThreads(Threads, _ =>
        {
            for (var i = 0; i < IncrementsPerThread; i++)
            {
                var state = KernelSpinLock.Acquire(ref shared.Lock);
                if (++shared.Inside != 1)
                    Interlocked.Increment(ref overlaps);
                shared.Counter++;
                shared.Inside--;
                KernelSpinLock.Release(ref shared.Lock, state);
            }
        });

        Assert.Equal(0, overlaps);
        Assert.Equal((long)Threads * IncrementsPerThread, shared.Counter);
    }

    [Fact]
    public void WaitersGetTheLockInTheOrderTheyAsked()
    {
        var shared = new Shared();
        var holder = KernelSpinLock.Acquire(ref shared.Lock);
        var order = new List<int>();
        var waiters = new List<Thread>();
        for (var w = 0; w < 6; w++)
        {
            var id = w;
            var thread = new Thread(() =>
            {
                var state = KernelSpinLock.Acquire(ref shared.Lock);
                order.Add(id);
                KernelSpinLock.Release(ref shared.Lock, state);
            });
            thread.Start();
            waiters.Add(thread);
            // Each waiter has its ticket before the next starts: tickets taken = holder + waiters so far.
            SpinUntil(() => NextTicket(ref shared.Lock) == id + 2);
        }

        KernelSpinLock.Release(ref shared.Lock, holder);
        waiters.ForEach(t => t.Join());
        Assert.Equal([0, 1, 2, 3, 4, 5], order);
    }

    [Fact]
    public void TryAcquireFailsWhileTheLockIsHeldAndRestoresInterrupts()
    {
        var shared = new Shared();
        var holder = KernelSpinLock.Acquire(ref shared.Lock);
        var tried = false;
        var stillEnabled = false;
        RunThreads(1, _ =>
        {
            tried = KernelSpinLock.TryAcquire(ref shared.Lock, out var ignored);
            stillEnabled = HalCpu.InterruptsEnabled;
        });
        Assert.False(tried);
        Assert.True(stillEnabled);

        KernelSpinLock.Release(ref shared.Lock, holder);
        Assert.True(KernelSpinLock.TryAcquire(ref shared.Lock, out var state));
        Assert.False(HalCpu.InterruptsEnabled);
        KernelSpinLock.Release(ref shared.Lock, state);
        Assert.True(HalCpu.InterruptsEnabled);
    }

    [Fact]
    public void KeepsWorkingAcrossTheTicketWrap()
    {
        var shared = new Shared();
        SetCounters(ref shared.Lock, int.MaxValue - 50);
        RunThreads(4, _ =>
        {
            for (var i = 0; i < 100; i++)
            {
                var state = KernelSpinLock.Acquire(ref shared.Lock);
                shared.Counter++;
                KernelSpinLock.Release(ref shared.Lock, state);
            }
        });

        Assert.Equal(400, shared.Counter);
        Assert.True(NextTicket(ref shared.Lock) < 0, "the ticket counter did not wrap");
        Assert.True(KernelSpinLock.TryAcquire(ref shared.Lock, out var held));
        KernelSpinLock.Release(ref shared.Lock, held);
    }

    [Fact]
    public void AcquireMasksInterruptsAndReleaseRestoresTheEarlierState()
    {
        var shared = new Shared();
        RunThreads(1, _ =>
        {
            var state = KernelSpinLock.Acquire(ref shared.Lock);
            Assert.True(state.WereEnabled);
            Assert.False(HalCpu.InterruptsEnabled);
            KernelSpinLock.Release(ref shared.Lock, state);
            Assert.True(HalCpu.InterruptsEnabled);

            HalCpu.DisableInterrupts();
            state = KernelSpinLock.Acquire(ref shared.Lock);
            Assert.False(state.WereEnabled);
            KernelSpinLock.Release(ref shared.Lock, state);
            Assert.False(HalCpu.InterruptsEnabled);
        });
    }

    [Fact]
    public void AcquireMaskedPanicsWithInterruptsEnabled()
    {
        var shared = new Shared();
        RunThreads(1, _ =>
        {
            var panic = Assert.Throws<KernelPanicException>(() => KernelSpinLock.AcquireMasked(ref shared.Lock));
            Assert.Equal("spinlock taken with interrupts enabled", panic.Message);

            HalCpu.DisableInterrupts();
            KernelSpinLock.AcquireMasked(ref shared.Lock);
            KernelSpinLock.ReleaseMasked(ref shared.Lock);
        });
    }

    [Fact]
    public void ReleasingALockNobodyHoldsPanics()
    {
        var shared = new Shared();
        var panic = Assert.Throws<KernelPanicException>(() => KernelSpinLock.ReleaseMasked(ref shared.Lock));
        Assert.Equal("released a spinlock nobody holds", panic.Message);
    }

    // SpinLock's fields are `next` then `serving`, two ints, in declaration order.
    private static int NextTicket(ref KernelSpinLock spinLock) => Volatile.Read(ref Unsafe.As<KernelSpinLock, int>(ref spinLock));

    private static void SetCounters(ref KernelSpinLock spinLock, int value)
    {
        ref var next = ref Unsafe.As<KernelSpinLock, int>(ref spinLock);
        next = value;
        Unsafe.Add(ref next, 1) = value;
    }

    // Each test thread starts with its interrupt flag on, like a CPU in the kernel; the test's own thread
    // may have been used by another test, so assertions about the flag run on fresh threads.
    private static void RunThreads(int count, Action<int> body)
    {
        var failures = new List<Exception>();
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() =>
        {
            try
            {
                body(i);
            }
            catch (Exception e)
            {
                lock (failures)
                    failures.Add(e);
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        if (failures.Count != 0)
            throw new AggregateException(failures);
    }

    private static void SpinUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            Thread.Yield();
        }
    }

    private sealed class Shared
    {
        public KernelSpinLock Lock;
        public long Counter;
        public int Inside;
    }
}
