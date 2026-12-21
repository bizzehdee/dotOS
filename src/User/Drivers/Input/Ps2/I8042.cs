using System;
using DotKernel.Drivers;

namespace DotKernel.Drivers.Ps2
{
    /// <summary>
    /// The i8042 controller and its two PS/2 ports (#55), through its data port and its status and command port. Bring-up
    /// follows the controller's documented order: disable both ports, flush, interrupts and translation off, self-test,
    /// find the second port, test each port's interface, then reset the devices behind them. Every wait is bounded:
    /// <c>pause</c> waits about a millisecond, and a wait gives up after <see cref="TimeoutPauses"/> of them.
    /// </summary>
    internal sealed class I8042
    {
        private const byte OutputFull = 0x01;
        private const byte InputFull = 0x02;
        private const byte FromSecondPort = 0x20;
        private const byte ReadConfiguration = 0x20;
        private const byte WriteConfiguration = 0x60;
        private const byte DisableSecond = 0xA7;
        private const byte EnableSecond = 0xA8;
        private const byte TestSecond = 0xA9;
        private const byte SelfTest = 0xAA;
        private const byte TestFirst = 0xAB;
        private const byte DisableFirst = 0xAD;
        private const byte EnableFirst = 0xAE;
        private const byte ToSecondPort = 0xD4;
        private const byte SelfTestPassed = 0x55;
        private const byte FirstInterrupt = 0x01;
        private const byte SecondInterrupt = 0x02;
        private const byte SecondClockOff = 0x20;
        private const byte Translation = 0x40;
        private const byte Acknowledge = 0xFA;
        private const byte Resend = 0xFE;
        private const byte ResetPassed = 0xAA;
        private const int FlushLimit = 32;
        private const int Retries = 3;

        /// <summary>How many pauses a wait lasts before it gives up: a device reset may take most of a second.</summary>
        public const int TimeoutPauses = 1000;

        private readonly RegisterBlock _data;
        private readonly RegisterBlock _control;
        private readonly Action _pause;

        public I8042(RegisterBlock data, RegisterBlock control, Action pause)
        {
            _data = data;
            _control = control;
            _pause = pause;
        }

        public bool HasSecondPort { get; private set; }

        public bool KeyboardReady { get; private set; }

        public bool MouseReady { get; private set; }

        /// <summary>The mouse's id after detection: 0 plain, 3 with a wheel, 4 with a wheel and five buttons.</summary>
        public byte MouseId { get; private set; }

        /// <summary>Brings the controller up with interrupts still off; false with <paramref name="problem"/> when the controller itself fails.</summary>
        public bool Initialise(out string problem)
        {
            problem = string.Empty;
            Command(DisableFirst);
            Command(DisableSecond);
            for (var i = 0; i < FlushLimit && (_control.Read8(0) & OutputFull) != 0; i++)
                _data.Read8(0);

            if (!ReadConfigurationByte(out var configuration))
                return Fail("the configuration byte could not be read", out problem);
            configuration &= unchecked((byte)~(FirstInterrupt | SecondInterrupt | Translation));
            WriteConfigurationByte(configuration);

            Command(SelfTest);
            if (!TryRead(out var result) || result != SelfTestPassed)
                return Fail("the controller failed its self-test", out problem);
            WriteConfigurationByte(configuration);      // some controllers reset it during the self-test

            Command(EnableSecond);
            HasSecondPort = ReadConfigurationByte(out var probe) && (probe & SecondClockOff) == 0;
            Command(DisableSecond);

            var firstWorks = Command(TestFirst) && TryRead(out result) && result == 0;
            var secondWorks = HasSecondPort && Command(TestSecond) && TryRead(out result) && result == 0;
            if (!firstWorks && !secondWorks)
                return Fail("neither port passed its interface test", out problem);
            if (firstWorks)
                Command(EnableFirst);
            if (secondWorks)
                Command(EnableSecond);

            KeyboardReady = firstWorks && ResetKeyboard();
            MouseReady = secondWorks && ResetMouse();
            return true;
        }

        /// <summary>Interrupts on for the ports whose devices are ready; translation stays off.</summary>
        public void EnableInterrupts()
        {
            if (!ReadConfigurationByte(out var configuration))
                return;
            configuration &= unchecked((byte)~Translation);
            if (KeyboardReady)
                configuration |= FirstInterrupt;
            if (MouseReady)
                configuration |= SecondInterrupt;
            WriteConfigurationByte(configuration);
        }

        /// <summary>The next byte waiting, and whether it came from the second port; false when none is waiting.</summary>
        public bool TryTake(out byte value, out bool fromMouse)
        {
            var status = _control.Read8(0);
            fromMouse = (status & FromSecondPort) != 0;
            value = 0;
            if ((status & OutputFull) == 0)
                return false;
            value = _data.Read8(0);
            return true;
        }

        // Reset, then scan code set 2 (translation is off, so it reaches us as set 2), then scanning on.
        private bool ResetKeyboard() =>
            Reset(false) && Send(false, 0xF0) && Send(false, 0x02) && Send(false, 0xF4);

        // Reset; the IntelliMouse knocks (sample rates 200, 100, 80, then 200, 200, 80), each followed by reading the id;
        // then reporting on.
        private bool ResetMouse()
        {
            if (!Reset(true))
                return false;
            TryRead(out _);                              // the id a reset mouse sends after 0xAA
            MouseId = 0;
            if (Knock(200, 100, 80) == 3)
            {
                MouseId = 3;
                if (Knock(200, 200, 80) == 4)
                    MouseId = 4;
            }

            return Send(true, 0xF4);
        }

        private byte Knock(byte first, byte second, byte third)
        {
            if (!Rate(first) || !Rate(second) || !Rate(third) || !Send(true, 0xF2) || !TryRead(out var id))
                return 0xFF;
            return id;
        }

        private bool Rate(byte samples) => Send(true, 0xF3) && Send(true, samples);

        private bool Reset(bool mouse) => Send(mouse, 0xFF) && TryRead(out var result) && result == ResetPassed;

        // A byte to a device, resent on 0xFE, until it acknowledges.
        private bool Send(bool mouse, byte value)
        {
            for (var attempt = 0; attempt < Retries; attempt++)
            {
                if (mouse && !Command(ToSecondPort))
                    return false;
                if (!WriteData(value) || !TryRead(out var reply))
                    return false;
                if (reply == Acknowledge)
                    return true;
                if (reply != Resend)
                    return false;
            }

            return false;
        }

        private bool ReadConfigurationByte(out byte value)
        {
            value = 0;
            return Command(ReadConfiguration) && TryRead(out value);
        }

        private void WriteConfigurationByte(byte value)
        {
            if (Command(WriteConfiguration))
                WriteData(value);
        }

        private bool Command(byte value)
        {
            if (!WaitToWrite())
                return false;
            _control.Write8(0, value);
            return true;
        }

        private bool WriteData(byte value)
        {
            if (!WaitToWrite())
                return false;
            _data.Write8(0, value);
            return true;
        }

        private bool WaitToWrite()
        {
            for (var i = 0; i < TimeoutPauses; i++)
            {
                if ((_control.Read8(0) & InputFull) == 0)
                    return true;
                _pause();
            }

            return false;
        }

        private bool TryRead(out byte value)
        {
            for (var i = 0; i < TimeoutPauses; i++)
            {
                if ((_control.Read8(0) & OutputFull) != 0)
                {
                    value = _data.Read8(0);
                    return true;
                }

                _pause();
            }

            value = 0;
            return false;
        }

        private static bool Fail(string text, out string problem)
        {
            problem = text;
            return false;
        }
    }
}
