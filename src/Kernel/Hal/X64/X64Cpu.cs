using DotKernel.Hal.Contracts;

namespace DotKernel.Hal.X64
{
    internal sealed class X64Cpu : IHalCpu
    {
        private X64Cpu()
        {
        }

        public static void Halt() => Instructions.HaltForever();
    }
}
