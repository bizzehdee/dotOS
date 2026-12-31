#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.Drivers.BcmGpio
{
    /// <summary>
    /// The pins of the Raspberry Pi's header (#131; "BCM2835 ARM Peripherals", chapter 6). The controller has 54. The others go to parts of the board, such as
    /// the SD card, and 0 and 1 to the memory that says what is plugged onto the header. Pins share registers, so only one thread may use this. Tested on the host.
    /// </summary>
    internal sealed class GpioPins : IGpio
    {
        public const uint First = 2;
        public const uint Last = 27;

        private const ulong Function = 0x00;                    // ten pins in each register, three bits a pin
        private const ulong Set = 0x1C;
        private const ulong Clear = 0x28;
        private const ulong Level = 0x34;
        private const ulong Pull = 0x94;
        private const ulong PullClock = 0x98;
        private const uint PinsPerFunction = 10;
        private const uint FunctionMask = 7;
        private const uint Input = 0;
        private const uint Output = 1;

        private readonly RegisterBlock _registers;
        private readonly Action _settle;

        /// <param name="settle">Waits at least 150 of the controller's cycles.</param>
        public GpioPins(RegisterBlock registers, Action settle)
        {
            _registers = registers;
            _settle = settle;
        }

        public Status GetPins(out uint first, out uint last)
        {
            first = First;
            last = Last;
            return Status.Ok;
        }

        public Status Read(uint pin, out PinMode mode, out bool isHigh)
        {
            mode = PinMode.Device;
            isHigh = false;
            if (!IsOnHeader(pin))
                return Status.NotFound;
            mode = ModeOf(pin);
            isHigh = (_registers.Read32(Level) & Bit(pin)) != 0;
            return Status.Ok;
        }

        public Status MakeInput(uint pin, PinPull pull)
        {
            if (pull > PinPull.Up)
                return Status.InvalidArgument;
            return Change(pin, () =>
            {
                SetFunction(pin, Input);
                _registers.Write32(Pull, (uint)pull);
                _settle();
                _registers.Write32(PullClock, Bit(pin));
                _settle();
                _registers.Write32(Pull, 0);
                _registers.Write32(PullClock, 0);
            });
        }

        // The level comes first, or the pin would start with the one it had last.
        public Status MakeOutput(uint pin, bool isHigh) => Change(pin, () =>
        {
            _registers.Write32(isHigh ? Set : Clear, Bit(pin));
            SetFunction(pin, Output);
        });

        private Status Change(uint pin, Action change)
        {
            if (!IsOnHeader(pin))
                return Status.NotFound;
            if (ModeOf(pin) == PinMode.Device)
                return Status.AlreadyExists;
            change();
            return Status.Ok;
        }

        private static bool IsOnHeader(uint pin) => pin >= First && pin <= Last;

        private static uint Bit(uint pin) => 1u << (int)pin;

        private static ulong FunctionRegister(uint pin) => Function + pin / PinsPerFunction * 4;

        private static int FunctionShift(uint pin) => (int)(pin % PinsPerFunction * 3);

        private PinMode ModeOf(uint pin)
        {
            var function = _registers.Read32(FunctionRegister(pin)) >> FunctionShift(pin) & FunctionMask;
            return function == Input ? PinMode.Input : function == Output ? PinMode.Output : PinMode.Device;
        }

        private void SetFunction(uint pin, uint function)
        {
            var register = FunctionRegister(pin);
            var shift = FunctionShift(pin);
            _registers.Write32(register, (_registers.Read32(register) & ~(FunctionMask << shift)) | function << shift);
        }
    }
}
