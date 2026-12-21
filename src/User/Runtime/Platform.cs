namespace DotKernel.User.Runtime
{
    /// <summary>The machine this program runs on (#51), from its own image's ELF header, named as driver manifests name it.</summary>
    public static unsafe class Platform
    {
        private const int MachineOffset = 18;
        private const ushort MachineX64 = 62;
        private const ushort MachineArm64 = 183;
        private const ushort MachineRiscV = 243;

        /// <summary><c>x64</c>, <c>arm64</c> or <c>riscv64</c>; empty for anything else.</summary>
        public static string Architecture
        {
            get
            {
                var machine = Start.Info == null ? (ushort)0 : *(ushort*)(Start.Info->ImageBase + MachineOffset);
                return machine switch
                {
                    MachineX64 => "x64",
                    MachineArm64 => "arm64",
                    MachineRiscV => "riscv64",
                    _ => string.Empty,
                };
            }
        }
    }
}
