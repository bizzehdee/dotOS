using DotKernel.Abi;
using DotKernel.Drivers;
using DotKernel.User.Runtime;
using System.Threading;

namespace DkDriver
{
    /// <summary>
    /// The device's logic: registers in, answers out. It sees only a RegisterBlock, so a test gives it a HostRegisterBlock.
    /// What a device answers is not trusted: a wait for it always ends.
    /// </summary>
    public sealed class FactorialDevice : IFactorial
    {
        private const ulong IdRegister = 0x00;
        private const ulong FactorialRegister = 0x08;
        private const ulong StatusRegister = 0x20;
        private const uint Id = 0xED;
        private const uint Busy = 1;
        private const uint MaxN = 12;
        private const int MaxLooks = 1000;

        private readonly RegisterBlock _registers;
        private Lock _lock = new Lock();
        private bool _retired;

        private FactorialDevice(RegisterBlock registers) => _registers = registers;

        /// <summary>The device behind <paramref name="registers"/>; InvalidArgument when its id register says it is another.</summary>
        public static Status Open(RegisterBlock registers, out FactorialDevice device)
        {
            device = (registers.Read32(IdRegister) & 0xFF) == Id ? new FactorialDevice(registers) : null;
            return device == null ? Status.InvalidArgument : Status.Ok;
        }

        public Status Compute(uint n, out uint result)
        {
            result = 0;
            if (n > MaxN)
                return Status.InvalidArgument;
            _lock.Enter();
            var status = _retired ? Status.DeviceRemoved : Run(n, out result);
            _lock.Exit();
            return status;
        }

        /// <summary>The device is going: waits for a request on it, and lets no other touch it.</summary>
        public void Retire()
        {
            _lock.Enter();
            _retired = true;
            _lock.Exit();
        }

        private Status Run(uint n, out uint result)
        {
            result = 0;
            _registers.Write32(FactorialRegister, n);
            for (var i = 0; i < MaxLooks; i++)
            {
                if (_registers.IsGone)
                    return Status.DeviceRemoved;
                if ((_registers.Read32(StatusRegister) & Busy) == 0)
                {
                    result = _registers.Read32(FactorialRegister);
                    return Status.Ok;
                }

                Thread.Sleep(1);
            }

            return Status.TimedOut;
        }
    }
}
