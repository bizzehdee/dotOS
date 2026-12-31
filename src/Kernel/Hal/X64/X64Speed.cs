using DotOS.Abi;

namespace DotKernel.Hal.X64
{
    /// <summary>
    /// What the registers with which a CPU picks its own speed are given (#102): Intel's HWP (SDM Vol. 3B, "Hardware-Controlled Performance States") and
    /// AMD's CPPC. The CPU may use its whole range, and the profile says what it prefers. Without hardware, and so tested on the host.
    /// </summary>
    internal static class X64Speed
    {
        private const ulong Field = 0xFF;

        /// <summary>IA32_HWP_REQUEST for what IA32_HWP_CAPABILITIES says.</summary>
        public static ulong HwpRequest(ulong capabilities, PowerProfile profile)
        {
            var highest = capabilities & Field;
            var lowest = capabilities >> 24 & Field;
            return lowest | highest << 8 | Preference(profile) << 24;
        }

        /// <summary>
        /// MSR_AMD_CPPC_REQ for what MSR_AMD_CPPC_CAP1 says; the largest value comes first here. Below the lowest non-linear speed a CPU gets slower
        /// without needing less energy for the same work.
        /// </summary>
        public static ulong CppcRequest(ulong capabilities, PowerProfile profile)
        {
            var highest = capabilities >> 24 & Field;
            var lowest = capabilities >> 8 & Field;
            return highest | lowest << 8 | Preference(profile) << 24;
        }

        // 0 is for speed and 255 for energy, with both vendors.
        private static ulong Preference(PowerProfile profile) => profile switch
        {
            PowerProfile.Performance => 0,
            PowerProfile.Saver => 0xC0,
            _ => 0x80,
        };
    }
}
