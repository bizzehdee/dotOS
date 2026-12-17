using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// What topology means for one x86 vendor (plan §17.1, §21: the first vendor-specific behaviour, #25).
    /// Implemented by structs and reached through <c>X64Topology.Describe&lt;TVendor&gt;</c>, a constrained
    /// generic call, so choosing the vendor costs no allocation or interface dispatch.
    /// </summary>
    internal interface ICpuVendor
    {
        /// <summary>
        /// The x2APIC-ID shifts when neither leaf 0x1F nor 0x0B describes the topology: below
        /// <paramref name="threadShift"/> is the thread, below <paramref name="packageShift"/> the package.
        /// </summary>
        void LegacyShifts(in CpuidSnapshot cpuid, out int threadShift, out int packageShift);

        /// <summary>Adds this vendor's cache description to <paramref name="place"/>; returns the last-level cache's sharing shift, or -1.</summary>
        int AddCaches(in CpuidSnapshot cpuid, ref CpuPlace place);

        /// <summary>Sets <paramref name="place"/>'s class, or its relative performance, on a hybrid part.</summary>
        void DescribeHybrid(in CpuidSnapshot cpuid, ref CpuPlace place);
    }
}
