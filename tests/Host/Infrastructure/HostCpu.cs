global using HalCpu = DotKernel.Tests.Host.Infrastructure.HostCpu;

using DotKernel.Hal.Contracts;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// The members of the kernel's <c>HalCpu</c> that dual-compiled code calls, for host threads: each host
/// thread stands for a CPU with its own interrupt flag, on at start.
/// </summary>
internal static class HostCpu
{
    [ThreadStatic]
    private static bool t_interruptsMasked;

    public static bool InterruptsEnabled => !t_interruptsMasked;

    public static InterruptState SaveAndDisableInterrupts()
    {
        var state = new InterruptState(!t_interruptsMasked);
        t_interruptsMasked = true;
        return state;
    }

    public static void RestoreInterrupts(InterruptState state)
    {
        if (state.WereEnabled)
            t_interruptsMasked = false;
    }

    public static void EnableInterrupts() => t_interruptsMasked = false;

    public static void DisableInterrupts() => t_interruptsMasked = true;

    public static int LoadAcquire(ref int location) => Volatile.Read(ref location);

    public static long LoadAcquire(ref long location) => Volatile.Read(ref location);

    // Yield rather than spin: the test host runs other test classes in parallel, and a ticket lock whose
    // next owner is descheduled makes every later waiter wait for it.
    public static void SpinWaitHint() => Thread.Yield();
}
