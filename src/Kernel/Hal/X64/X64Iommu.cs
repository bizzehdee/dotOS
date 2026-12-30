using System.Threading;
using DotKernel.Core;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>Finds the machine's IOMMUs (#73): Intel's in the ACPI table <c>DMAR</c>, AMD's in <c>IVRS</c>.</summary>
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
            if (!platform->HasAcpi)
                return false;
            if (!platform->Acpi.TryFind(Dmar.Signature, out var table, out var length))
                return TryStartAmd(platform, index, out iommu, out problem);
            if (!Dmar.TryRead(table, length, &PciConfiguration.Read, out var dmar) || dmar.IsOptedOut)
            {
                problem = dmar.IsOptedOut ? "the firmware asks not to" : "its ACPI table is damaged";
                return index == 0;
            }

            if (!dmar.TryGetUnit(index, out var registers, out var bytes))
                return false;
            if (!IsPlace(registers, bytes))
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
            if (!platform->HasAcpi)
                return false;
            if (!platform->Acpi.TryFind(Dmar.Signature, out var table, out var length))
            {
                return platform->Acpi.TryFind(Ivrs.Signature, out table, out length) && Ivrs.TryRead(table, length, &PciConfiguration.Read, out var ivrs)
                    && ivrs.TryGetReservation(index, out requesterId, out first, out last);
            }

            return Dmar.TryRead(table, length, &PciConfiguration.Read, out var dmar) && dmar.TryGetReservation(index, out requesterId, out first, out last);
        }

        public static void Clean(ulong address, ulong bytes)
        {
            Interlocked.MemoryBarrier();
            for (var at = address & ~(CacheLine - 1); at < address + bytes; at += CacheLine)
                Instructions.FlushCacheLine(at);
            Interlocked.MemoryBarrier();
        }

        [KernelAllocates]
        private static bool TryStartAmd(PlatformAccess* platform, int index, out IIommu iommu, out string problem)
        {
            iommu = null;
            problem = string.Empty;
            if (!platform->Acpi.TryFind(Ivrs.Signature, out var table, out var length))
                return false;
            if (!Ivrs.TryRead(table, length, &PciConfiguration.Read, out var ivrs))
            {
                problem = "its ACPI table is damaged";
                return index == 0;
            }

            if (!ivrs.TryGetUnit(index, out var registers, out var function, out var capability, out var flags))
                return false;
            if (!IsPlace(registers, AmdViIommu.RegisterBytes))
                problem = "its registers are nowhere";
            else
                iommu = AmdViIommu.TryStart(platform, platform->MapDevice(new PhysAddr(registers), AmdViIommu.RegisterBytes).Value, ivrs, index, function, capability, flags, out problem);
            return true;
        }

        private static bool IsPlace(ulong registers, ulong bytes) =>
            registers != 0 && registers % 4096 == 0 && registers + bytes > registers && registers + bytes <= 1UL << 48;
    }
}
