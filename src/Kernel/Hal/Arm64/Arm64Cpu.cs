using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.Arm64
{
    internal sealed class Arm64Cpu : IHalCpu
    {
        private Arm64Cpu()
        {
        }

        public static void Halt() => Instructions.HaltForever();
    }
}
