#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>
    /// One interrupt of an event device (#69): each time it comes, the ACPI subsystem runs the firmware's method for it, and only then is
    /// it acknowledged, since a level-triggered line stays up until the method has dealt with it. Tested on the host.
    /// </summary>
    internal sealed class EventLine
    {
        /// <summary>One that comes more often than this in a second never stops, and is given up.</summary>
        public const int MostInASecond = 1000;

        private const ulong Second = 1_000_000_000;
        private const ulong RetryMilliseconds = 1000;

        private readonly string _name;
        private readonly byte _index;
        private readonly IAcpiDevice _firmware;
        private readonly Irq _irq;
        private readonly Func<ulong> _now;
        private ulong _since;
        private int _times;
        private bool _hasFailed;

        /// <param name="index">Which of the device's interrupts it is.</param>
        /// <param name="now">The monotonic clock, in nanoseconds.</param>
        public EventLine(string name, byte index, IAcpiDevice firmware, Irq irq, Func<ulong> now)
        {
            _name = name;
            _index = index;
            _firmware = firmware;
            _irq = irq;
            _now = now;
        }

        /// <summary>Until the device goes, or the interrupt is given up.</summary>
        public void Run()
        {
            while (true)
            {
                var status = _irq.Wait();
                if (status == Status.WouldBlock)
                    continue;
                if (status != Status.Ok)
                    return;
                if (!TryHandle() || IsStorm())
                {
                    _irq.Close();
                    return;
                }

                _irq.Acknowledge();
            }
        }

        private bool TryHandle()
        {
            while (true)
            {
                var status = _firmware.HandleEvent(_index);
                switch (status)
                {
                    case Status.Ok:
                        return true;
                    case Status.WrongType:
                        // The ACPI subsystem says why, each time.
                        if (!_hasFailed)
                            Debug.Print(_name + ": the firmware's method failed");
                        _hasFailed = true;
                        return true;
                    case Status.WouldBlock:
                    case Status.PeerDied:
                        // The ACPI subsystem starts again. Waiting on the interrupt ends at once when the device goes; if it comes
                        // again meanwhile, the method that is still to run covers it.
                        if (_irq.Wait(RetryMilliseconds) is Status.Ok or Status.TimedOut or Status.WouldBlock)
                            continue;
                        return false;
                    case Status.NotFound:
                        Debug.Print(_name + " has no method and is given up");
                        return false;
                    default:
                        return false;
                }
            }
        }

        private bool IsStorm()
        {
            var now = _now();
            if (now - _since >= Second)
            {
                _since = now;
                _times = 0;
            }

            if (++_times <= MostInASecond)
                return false;
            Debug.Print(_name + " does not stop and is given up");
            return true;
        }
    }
}
