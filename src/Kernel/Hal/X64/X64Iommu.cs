using System.Threading;
using DotKernel.Core;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>Finds the machine's IOMMUs (#73): Intel's in the ACPI table <c>DMAR</c>.</summary>
    internal sealed unsafe class X64Iommu : IHalIommu
    {
        private const ulong CacheLine = 64;             // on every x86-64 CPU

        private X64Iommu()
        {
        }

        [KernelAllocates]
        public static bool TryStart(PlatformAccess* platform, int index, out IIommu iommu, out string problem)
        {
            iommu = null;
            problem = string.Empty;
            if (!platform->HasAcpi || !platform->Acpi.TryFind(Dmar.Signature, out var table, out var length))
                return false;
            if (!Dmar.TryRead(table, length, &ReadConfiguration, out var dmar) || dmar.IsOptedOut)
            {
                problem = dmar.IsOptedOut ? "the firmware asks not to" : "its ACPI table is damaged";
                return index == 0;
            }

            if (!dmar.TryGetUnit(index, out var registers, out var bytes))
                return false;
            if (registers == 0 || registers % 4096 != 0 || registers + bytes < registers || registers + bytes > 1UL << 48)
                problem = "its registers are nowhere";
            else
                iommu = VtdIommu.TryStart(platform, platform->MapDevice(new PhysAddr(registers), bytes).Value, bytes, dmar, index, out problem);
            return true;
        }

        public static bool TryGetReservation(PlatformAccess* platform, int index, out uint requesterId, out ulong first, out ulong last)
        {
            requesterId = 0;
            first = 1;
            last = 0;
            return platform->HasAcpi && platform->Acpi.TryFind(Dmar.Signature, out var table, out var length)
                && Dmar.TryRead(table, length, &ReadConfiguration, out var dmar) && dmar.TryGetReservation(index, out requesterId, out first, out last);
        }

        public static void Clean(ulong address, ulong bytes)
        {
            Interlocked.MemoryBarrier();
            for (var at = address & ~(CacheLine - 1); at < address + bytes; at += CacheLine)
                Instructions.FlushCacheLine(at);
            Interlocked.MemoryBarrier();
        }

        // Through the configuration ports, which the kernel keeps for itself (HardwareRules). The caller holds the lock around the IOMMUs.
        private static uint ReadConfiguration(uint requesterId, uint offset)
        {
            const ushort address = 0xCF8;
            const ushort data = 0xCFC;
            Instructions.OutDword(address, 1U << 31 | requesterId << 8 | offset);
            return Instructions.InDword(data);
        }
    }
}
