#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.ShellSubsystem
{
    /// <summary>The pins on the board's header (#131). Tested on the host.</summary>
    internal sealed class GpioCommand
    {
        private const string Usage = "gpio, or gpio <pin>, or gpio <pin> high|low, or gpio <pin> in [up|down]";

        private readonly IGpio _pins;
        private readonly Action<string> _writeLine;

        public GpioCommand(IGpio pins, Action<string> writeLine)
        {
            _pins = pins;
            _writeLine = writeLine;
        }

        public void Run(string[] words)
        {
            if (words.Length == 1)
            {
                List();
                return;
            }

            if (!uint.TryParse(words[1], out var pin) || words.Length > 4)
            {
                _writeLine(Usage);
                return;
            }

            var status = Status.Ok;
            if (words.Length == 3 && words[2] is "high" or "low")
                status = _pins.MakeOutput(pin, words[2] == "high");
            else if (words.Length >= 3 && words[2] == "in" && (words.Length == 3 || words[3] is "up" or "down"))
                status = _pins.MakeInput(pin, words.Length == 3 ? PinPull.None : words[3] == "up" ? PinPull.Up : PinPull.Down);
            else if (words.Length != 2)
            {
                _writeLine(Usage);
                return;
            }

            if (status == Status.Ok)
                status = Show(pin);
            if (status != Status.Ok)
                _writeLine("gpio " + pin.ToString() + ": " + (status == Status.NotFound ? "no such pin on the header"
                    : status == Status.AlreadyExists ? "in use by a device of the board" : "failed: status " + ((ulong)status).ToString()));
        }

        private void List()
        {
            var status = _pins.GetPins(out var first, out var last);
            for (var pin = first; status == Status.Ok && pin <= last; pin++)
                status = Show(pin);
            if (status != Status.Ok)
                _writeLine("the pins cannot be read: status " + ((ulong)status).ToString());
        }

        private Status Show(uint pin)
        {
            var status = _pins.Read(pin, out var mode, out var isHigh);
            if (status == Status.Ok)
                _writeLine("gpio " + pin.ToString() + ": " + (mode == PinMode.Input ? "in, " : mode == PinMode.Output ? "out, " : "in use by a device, ") + (isHigh ? "high" : "low"));
            return status;
        }
    }
}
