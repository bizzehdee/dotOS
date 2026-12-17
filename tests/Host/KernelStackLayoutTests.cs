using DotKernel.Core.Mm;
using Xunit;

namespace DotKernel.Tests.Host;

/// <summary>
/// The kernel stack shape (src/Kernel/Core/Mm/KernelStackLayout.cs, #23): 16 KiB stacks in the upper half
/// of 32 KiB slots, so the arm64 and riscv64 trap entries can tell a stack from its guard by bit 14.
/// </summary>
public sealed class KernelStackLayoutTests
{
    [Fact]
    public void EveryAddressInAStackHasBit14SetAndEveryGuardAddressHasItClear()
    {
        foreach (var slot in new ulong[] { 0, 1, 7, KernelStackLayout.SlotCount - 1 })
        {
            var stackBase = KernelStackLayout.StackBase(slot);
            for (ulong offset = 0; offset < KernelStackLayout.StackBytes; offset += 8)
            {
                Assert.NotEqual(0UL, (stackBase + offset) & (1UL << KernelStackLayout.SizeShift));
                Assert.Equal(0UL, (stackBase - 8 - offset) & (1UL << KernelStackLayout.SizeShift));
                Assert.True(KernelStackLayout.IsWindowGuard(stackBase - 8 - offset));
                Assert.False(KernelStackLayout.IsWindowGuard(stackBase + offset));
            }
        }
    }

    [Fact]
    public void TheStackHoldingAnAddressIsItsSlotsUpperHalf()
    {
        var stackBase = KernelStackLayout.StackBase(5);

        Assert.True(KernelStackLayout.TryWindowStack(stackBase + 100, out var low, out var high));
        Assert.Equal(stackBase, low);
        Assert.Equal(stackBase + KernelStackLayout.StackBytes, high);
        Assert.False(KernelStackLayout.TryWindowStack(stackBase - 1, out _, out _));
        Assert.False(KernelStackLayout.TryWindowStack(KernelStackLayout.WindowBase - KernelStackLayout.StackBytes / 2, out _, out _));
    }

    [Fact]
    public void OnlyAStacksBaseNamesItsSlot()
    {
        Assert.True(KernelStackLayout.TrySlotOf(KernelStackLayout.StackBase(9), out var slot));
        Assert.Equal(9UL, slot);
        Assert.False(KernelStackLayout.TrySlotOf(KernelStackLayout.StackBase(9) + 4096, out _));
        Assert.False(KernelStackLayout.TrySlotOf(KernelStackLayout.WindowBase, out _));
        Assert.False(KernelStackLayout.TrySlotOf(KernelStackLayout.WindowBase + KernelStackLayout.WindowSize + KernelStackLayout.StackBytes, out _));
    }

    [Fact]
    public void TheWindowIsSlotAligned()
    {
        Assert.Equal(0UL, KernelStackLayout.WindowBase % KernelStackLayout.SlotBytes);
        Assert.Equal(KernelStackLayout.StackBytes * 2, KernelStackLayout.SlotBytes);
        Assert.Equal(16UL * 1024, KernelStackLayout.StackBytes);
    }
}
