using System;
using System.Threading;
using DotKernel.Hal.Acpi;
using DotKernel.Hal.Contracts;
using DotKernel.Hal.Limine;
using DotOS.Abi;

namespace DotKernel.Hal.X64
{
    internal sealed unsafe partial class X64Cpu : IHalCpu
    {
        private const ulong Cr0WriteProtect = 1UL << 16;
        private const ulong Cr4OsXsave = 1UL << 18;
        private const ulong Cr4Smep = 1UL << 20;
        private const ulong Cr4Smap = 1UL << 21;
        private const ulong Cr4GlobalPages = 1UL << 7;
        private const ulong Cr4Pcid = 1UL << 17;
        private const uint MsrEfer = 0xC000_0080;
        private const ulong EferNoExecuteEnable = 1UL << 11;
        private const uint Xcr0 = 0;
        private const ulong Xcr0X87 = 1UL << 0;
        private const ulong Xcr0Sse = 1UL << 1;
        private const ulong Xcr0Avx = 1UL << 2;
        private const uint CpuidLeafXsave = 0xD;

        // The features in the order the boot report lists them.
        private const int ReportedFeatureCount = 19;

        private const int RdseedRetries = 100;
        private const int RdrandRetries = 10;

        private static CpuVendor s_vendor;
        private static uint s_signature;
        private static X64Feature s_present;
        private static X64Feature s_enabled;
        private static X64Speculation s_speculation;

        private X64Cpu()
        {
        }

        public static void Detect(Requests* requests)
        {
            s_vendor = CpuidFeatures.ReadVendor(out var maxLeaf);
            s_signature = CpuidFeatures.ReadSignature();
            s_present = CpuidFeatures.ReadFeatures(maxLeaf);
            s_speculation = X64Speculation.Choose(ReadSpeculationFacts(maxLeaf));
        }

        public static CpuIdentity Identity => new(VendorName(s_vendor), "CPUID signature", s_signature);

        public static string BaselineName => "x86-64-v2";

        public static bool MeetsBaseline => (s_present & X64Feature.X86_64V2) == X64Feature.X86_64V2;

        public static void EnableFeatures()
        {
            if (Has(X64Feature.Xsave))
            {
                Instructions.WriteCr4(Instructions.ReadCr4() | Cr4OsXsave);
                var xcr0 = Xcr0X87 | Xcr0Sse;
                if (Has(X64Feature.Avx))
                    xcr0 |= Xcr0Avx;
                Instructions.WriteExtendedControlRegister(Xcr0, xcr0);
                CpuidResult sizes;
                Instructions.Cpuid(CpuidLeafXsave, 0, &sizes);
                Instructions.UseXsaveForTraps(sizes.Ebx);   // EBX: the area size for the current XCR0
                s_enabled |= X64Feature.Xsave;
                if ((xcr0 & Xcr0Avx) != 0)
                    s_enabled |= X64Feature.Avx;
            }

            if (Has(X64Feature.NoExecute))
            {
                var efer = Instructions.ReadMsr(MsrEfer);
                if ((efer & EferNoExecuteEnable) == 0)
                    Instructions.WriteMsr(MsrEfer, efer | EferNoExecuteEnable);
                s_enabled |= X64Feature.NoExecute;
            }

            var cr0 = Instructions.ReadCr0();
            if ((cr0 & Cr0WriteProtect) == 0)
                Instructions.WriteCr0(cr0 | Cr0WriteProtect);
            s_enabled |= X64Feature.WriteProtect;

            var cr4 = Instructions.ReadCr4();
            if (Has(X64Feature.Smep))
            {
                cr4 |= Cr4Smep;
                s_enabled |= X64Feature.Smep;
            }

            if (Has(X64Feature.Smap))
            {
                cr4 |= Cr4Smap;
                s_enabled |= X64Feature.Smap;
            }

            // Kernel mappings are global (#29), so an address-space switch keeps them. Not while they must be out of a program's reach.
            if (IsolatesPrograms)
            {
                cr4 &= ~Cr4GlobalPages;
            }
            else if (Has(X64Feature.GlobalPages))
            {
                cr4 |= Cr4GlobalPages;
                s_enabled |= X64Feature.GlobalPages;
            }

            // PCIDs tag user TLB entries by address space (#29). Only with INVPCID, which drops one PCID's
            // entries on this CPU without switching to it. CR4.PCIDE needs CR3's PCID field zero, which it is
            // until the first user address space.
            if (Has(X64Feature.Pcid) && Has(X64Feature.Invpcid) && (Instructions.ReadCr3() & 0xFFF) == 0)
            {
                cr4 |= Cr4Pcid;
                s_enabled |= X64Feature.Pcid | X64Feature.Invpcid;
            }

            Instructions.WriteCr4(cr4);

            // CLAC is undefined until CR4.SMAP is on.
            if ((s_enabled & X64Feature.Smap) != 0)
                Instructions.UseSmapForTraps();
        }

        public static int FeatureCount => ReportedFeatureCount;

        public static CpuFeature GetFeature(int index)
        {
            var feature = (X64Feature)(1UL << index);
            var state = (s_enabled & feature) != 0 ? FeatureState.Enabled
                : (s_present & feature) != 0 ? FeatureState.Present
                : FeatureState.Absent;
            return new CpuFeature(FeatureName(feature), state);
        }

        // RDSEED gives conditioned entropy straight from the source; RDRAND a DRBG output reseeded from it.
        // Either can report a transient failure (CF clear), so each is retried a bounded number of times,
        // as Intel's guidance suggests (DRNG Software Implementation Guide, 5.2 and 5.3).
        public static bool TryReadHardwareRandom(out ulong value, out string source)
        {
            ulong result = 0;
            if (Has(X64Feature.Rdseed))
            {
                for (var i = 0; i < RdseedRetries; i++)
                {
                    if (Instructions.ReadRdseed(&result) != 0)
                    {
                        value = result;
                        source = "RDSEED";
                        return true;
                    }
                }
            }

            if (Has(X64Feature.Rdrand))
            {
                for (var i = 0; i < RdrandRetries; i++)
                {
                    if (Instructions.ReadRdrand(&result) != 0)
                    {
                        value = result;
                        source = "RDRAND";
                        return true;
                    }
                }
            }

            value = 0;
            source = null;
            return false;
        }

        public static ulong ReadCycleCounter() => Instructions.ReadTimeStampCounter();

        public static void RaiseInvalidInstruction() => Instructions.InvalidInstruction();

        public static void EnableInterrupts() => Instructions.EnableInterrupts();

        public static void DisableInterrupts() => Instructions.DisableInterrupts();

        public static InterruptState SaveAndDisableInterrupts() => new(Instructions.SaveAndDisableInterrupts() != 0);

        public static void RestoreInterrupts(InterruptState state)
        {
            if (state.WereEnabled)
                Instructions.EnableInterrupts();
        }

        public static bool InterruptsEnabled => Instructions.InterruptsEnabled() != 0;

        // Volatile.Read is a plain load under x86's ordering here.
        public static int LoadAcquire(ref int location) => Volatile.Read(ref location);

        public static long LoadAcquire(ref long location) => Volatile.Read(ref location);

        public static void SpinWaitHint() => Instructions.SpinWaitHint();

        // The vendor's topology leaves through ICpuVendor (plan §21: the first vendor-specific behaviour), then
        // the node from the SRAT by APIC ID.
        public static void DescribeThisCpu(PlatformAccess* platform, out CpuPlace place)
        {
            var cpuid = CaptureTopologyLeaves();
            if (s_vendor == CpuVendor.Amd)
                X64Topology.Describe<AmdTopology>(cpuid, out place);
            else
                X64Topology.Describe<IntelTopology>(cpuid, out place);

            if (platform->HasAcpi && platform->Acpi.TryFind(Srat.Signature, out var table, out var length)
                && Srat.TryRead(table, length, out var srat) && srat.TryFindApicNode(X64Topology.ApicId(cpuid), out var node))
                place.Node = node;
        }

        public static void SetCpuLocal(CpuLocal* local)
        {
            X64Mmu.PrepareEntry(local);
            Instructions.SetCpuLocal(local);
        }

        public static CpuLocal* CpuLocal => Instructions.ReadCpuLocal();

        public static void WaitForInterrupt() => Instructions.WaitForInterrupt();

        public static void WaitForInterrupt(IdleState state) => Instructions.WaitByMwait(state.Argument);

        public static void Halt() => Instructions.HaltForever();

        // CPUID.(7,0):EDX[29] says IA32_ARCH_CAPABILITIES (MSR 0x10A) exists; its bit 0, RDCL_NO, says the CPU is not
        // affected by Meltdown, and bit 1, IBRS_ALL, that it has enhanced IBRS (Intel SDM Vol. 4, "IA32_ARCH_CAPABILITIES").
        // AMD CPUs are not affected by Meltdown whether or not they report it, as Linux also assumes.
        private const uint LeafStructured = 7;
        private const int ArchCapabilitiesBit = 29;
        private const uint MsrArchCapabilities = 0x10A;
        private const uint MsrSpeculationControl = 0x48;
        private const ulong EferAutomaticIbrs = 1UL << 21;
        private const uint LeafExtendedCapacity = 0x8000_0008;
        private const uint LeafExtendedFeatures2 = 0x8000_0021;
        private const uint LeafTopology = 0xB;
        private const int HyperThreadingBit = 28;

        public static bool HasIoPorts => true;

        public static ulong ReadDevice(ulong address, int bytes) => bytes switch
        {
            1 => Instructions.MmioRead8(address),
            2 => Instructions.MmioRead16(address),
            4 => Instructions.MmioRead32(address),
            _ => Instructions.MmioRead64(address),
        };

        public static void WriteDevice(ulong address, int bytes, ulong value)
        {
            switch (bytes)
            {
                case 1: Instructions.MmioWrite8(address, (byte)value); break;
                case 2: Instructions.MmioWrite16(address, (ushort)value); break;
                case 4: Instructions.MmioWrite32(address, (uint)value); break;
                default: Instructions.MmioWrite64(address, value); break;
            }
        }

        public static uint ReadPort(ushort port, int bytes) => bytes switch
        {
            1 => Instructions.InByte(port),
            2 => Instructions.InWord(port),
            _ => Instructions.InDword(port),
        };

        public static void WritePort(ushort port, int bytes, uint value)
        {
            switch (bytes)
            {
                case 1: Instructions.OutByte(port, (byte)value); break;
                case 2: Instructions.OutWord(port, (ushort)value); break;
                default: Instructions.OutDword(port, value); break;
            }
        }

        // The ports the kernel drives (#54): both legacy PICs, the PIT and its gate, the POST delay port, COM1, QEMU's debug
        // exit, and the ACPI PM timer when it is a port block.
        public static bool TryGetKernelPorts(int index, out ulong first, out ulong count)
        {
            first = 0;
            count = 0;
            switch (index)
            {
                case 0: first = 0x20; count = 2; break;
                case 1: first = 0xA0; count = 2; break;
                case 2: first = 0x40; count = 4; break;
                case 3: first = 0x61; count = 1; break;
                case 4: first = 0x80; count = 1; break;
                case 5: first = 0x3F8; count = 8; break;
                case 6: first = 0xF4; count = 4; break;
                case 7: first = PmTimer.PortFirst; count = PmTimer.PortCount; break;
                default: return false;
            }

            return true;
        }

        // The running process's I/O permission bitmap into this CPU's TSS (#54).
        public static void SetIoPermissions(byte* bitmap, ulong key) => X64Trap.SetIoBitmap((int)CpuLocal->Index, bitmap, key);

        // x64 DMA is cache-coherent: only the ordering of the CPU's stores before the device is told.
        public static void SyncDma(ulong address, ulong bytes, ulong direction) => System.Threading.Interlocked.MemoryBarrier();

        /// <summary>Whether programs run on page tables without the kernel (#113).</summary>
        internal static bool IsolatesPrograms => s_speculation.IsolatesPrograms;

        public static SpeculationReport Speculation => new(
            s_speculation.IsolatesPrograms ? SpeculationStatus.Guarded : SpeculationStatus.NotAffected,
            s_vendor == CpuVendor.Amd ? "AMD" : s_speculation.IsolatesPrograms ? "no RDCL_NO" : "RDCL_NO",
            SpeculationStatus.Guarded,
            null,
            s_speculation.Guard switch
            {
                BranchGuard.AutomaticIbrs => "Automatic IBRS",
                BranchGuard.Ibrs => "IBRS, always on",
                BranchGuard.IbrsOnEntry => "IBRS on each entry",
                _ => null,
            },
            s_speculation.HasBarrier ? "IBPB" : null,
            s_speculation.GuardsNeighbours ? "STIBP" : null);

        /// <summary>The MSRs are each CPU's own, and forget with it.</summary>
        public static void GuardSpeculation(PlatformAccess* platform)
        {
            if (s_speculation.Guard == BranchGuard.AutomaticIbrs)
                Instructions.WriteMsr(MsrEfer, Instructions.ReadMsr(MsrEfer) | EferAutomaticIbrs);
            if (s_speculation.Control != 0)
                Instructions.WriteMsr(MsrSpeculationControl, s_speculation.Control);
            Instructions.WriteSpeculationOnEntry(s_speculation.Guard == BranchGuard.IbrsOnEntry ? s_speculation.Control : 0);
        }

        // Return addresses are not signed here: the next function at once.
        public static void StartSigningReturns(ulong keyLow, ulong keyHigh, delegate*<Requests*, ImageLayout*, void> next, Requests* requests, ImageLayout* layout) =>
            next(requests, layout);

        public static void SetProgramKey(ulong keyLow, ulong keyHigh)
        {
        }

        public static void SeparatePrograms() => Instructions.SeparatePrograms(s_speculation.HasBarrier);

        private static X64SpeculationFacts ReadSpeculationFacts(uint maxLeaf)
        {
            var facts = new X64SpeculationFacts { IsIntel = s_vendor == CpuVendor.Intel, IsAmd = s_vendor == CpuVendor.Amd };
            CpuidResult r;
            if (maxLeaf >= LeafStructured)
            {
                Instructions.Cpuid(LeafStructured, 0, &r);
                facts.Leaf7Edx = r.Edx;
                if (r.Eax >= 2)
                {
                    Instructions.Cpuid(LeafStructured, 2, &r);
                    facts.Leaf7Sub2Edx = r.Edx;
                }
            }

            if ((facts.Leaf7Edx & (1u << ArchCapabilitiesBit)) != 0)
                facts.ArchCapabilities = Instructions.ReadMsr(MsrArchCapabilities);

            Instructions.Cpuid(LeafExtendedMax, 0, &r);
            var maxExtended = r.Eax;
            if (maxExtended >= LeafExtendedCapacity)
            {
                Instructions.Cpuid(LeafExtendedCapacity, 0, &r);
                facts.ExtendedLeaf8Ebx = r.Ebx;
            }

            if (maxExtended >= LeafExtendedFeatures2)
            {
                Instructions.Cpuid(LeafExtendedFeatures2, 0, &r);
                facts.ExtendedLeaf21Eax = r.Eax;
            }

            // Leaf 0Bh, level 0: the logical processors of a core. Without it, HTT says that a package has several, which may be threads.
            Instructions.Cpuid(1, 0, &r);
            facts.HasThreads = (r.Edx & (1u << HyperThreadingBit)) != 0;
            if (maxLeaf >= LeafTopology)
            {
                Instructions.Cpuid(LeafTopology, 0, &r);
                if ((r.Ebx & 0xFFFF) != 0)
                    facts.HasThreads = (r.Ebx & 0xFFFF) > 1;
            }

            return facts;
        }

        private static bool Has(X64Feature feature) => (s_present & feature) != 0;

        /// <summary>Whether CR4.PCIDE is on, so user address spaces get PCIDs (#29).</summary>
        internal static bool PcidEnabled => (s_enabled & X64Feature.Pcid) != 0;

        // Every leaf X64Topology or a vendor reads, each only below its MAX_LEAF: an out-of-range leaf would
        // return the highest basic leaf's data. Sub-leaves stop where the CPU says there are no more.
        private static CpuidSnapshot CaptureTopologyLeaves()
        {
            var snapshot = default(CpuidSnapshot);
            CpuidResult r;
            Instructions.Cpuid(0, 0, &r);
            var maxBasic = r.Eax;
            Capture(ref snapshot, 0x01, 0);
            if (maxBasic >= 0x04)
                CaptureUntilEmpty(ref snapshot, 0x04, type: true);
            if (maxBasic >= 0x07)
                Capture(ref snapshot, 0x07, 0);
            if (maxBasic >= 0x0B)
                CaptureUntilEmpty(ref snapshot, 0x0B, type: false);
            if (maxBasic >= 0x1A)
                Capture(ref snapshot, 0x1A, 0);
            if (maxBasic >= 0x1F)
                CaptureUntilEmpty(ref snapshot, 0x1F, type: false);

            Instructions.Cpuid(0x8000_0000, 0, &r);
            var maxExtended = r.Eax;
            if (maxExtended >= 0x8000_0001)
                Capture(ref snapshot, 0x8000_0001, 0);
            if (maxExtended >= 0x8000_0008)
                Capture(ref snapshot, 0x8000_0008, 0);
            if (maxExtended >= 0x8000_001D)
                CaptureUntilEmpty(ref snapshot, 0x8000_001D, type: true);
            if (maxExtended >= 0x8000_001E)
                Capture(ref snapshot, 0x8000_001E, 0);
            if (maxExtended >= 0x8000_0026)
                CaptureUntilEmpty(ref snapshot, 0x8000_0026, type: false, levelInEcx: true);
            return snapshot;
        }

        private static void Capture(ref CpuidSnapshot snapshot, uint leaf, uint subleaf)
        {
            CpuidResult r;
            Instructions.Cpuid(leaf, subleaf, &r);
            snapshot.Add(leaf, subleaf, r);
        }

        // Cache leaves end at a type of 0; topology leaves at EBX[15:0] = 0, or ECX[15:8] = 0 for 8000_0026.
        private static void CaptureUntilEmpty(ref CpuidSnapshot snapshot, uint leaf, bool type, bool levelInEcx = false)
        {
            for (uint sub = 0; sub < 8; sub++)
            {
                CpuidResult r;
                Instructions.Cpuid(leaf, sub, &r);
                snapshot.Add(leaf, sub, r);
                var last = type ? (r.Eax & 0x1F) == 0 : levelInEcx ? ((r.Ecx >> 8) & 0xFF) == 0 : (r.Ebx & 0xFFFF) == 0;
                if (last)
                    return;
            }
        }

        private static string VendorName(CpuVendor vendor) => vendor switch
        {
            CpuVendor.Amd => "AMD",
            CpuVendor.Intel => "Intel",
            _ => "unknown vendor",
        };

        private static string FeatureName(X64Feature feature) => feature switch
        {
            X64Feature.Sse3 => "SSE3",
            X64Feature.Ssse3 => "SSSE3",
            X64Feature.Sse41 => "SSE4.1",
            X64Feature.Sse42 => "SSE4.2",
            X64Feature.Popcnt => "POPCNT",
            X64Feature.Cmpxchg16b => "CMPXCHG16B",
            X64Feature.LahfSahf => "LAHF-SAHF",
            X64Feature.Xsave => "XSAVE",
            X64Feature.Avx => "AVX",
            X64Feature.Avx2 => "AVX2",
            X64Feature.NoExecute => "NX",
            X64Feature.WriteProtect => "WP",
            X64Feature.Smep => "SMEP",
            X64Feature.Smap => "SMAP",
            X64Feature.Rdrand => "RDRAND",
            X64Feature.Rdseed => "RDSEED",
            X64Feature.GlobalPages => "PGE",
            X64Feature.Pcid => "PCID",
            X64Feature.Invpcid => "INVPCID",
            _ => "?",
        };
    }
}
