#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>One battery's bay (#67; ACPI 6.x, "Control Method Batteries").</summary>
    internal sealed class Battery : WatchedDevice, IBattery
    {
        // _STA's bit for a battery in the bay, and the notification that it is another one, or knows its capacity better.
        private const ulong InBay = 1 << 4;
        private const uint InformationChanged = 0x81;
        private const uint AllStates = (uint)(BatteryState.Discharging | BatteryState.Charging | BatteryState.Critical);
        private const uint InAmperes = 1;
        private const ulong Period = 30 * Second;

        private readonly IAcpiDevice _firmware;
        private volatile bool _isInformationOld = true;
        private volatile Reading? _reading;
        private volatile Information? _information;

        public Battery(ulong id, IAcpiDevice firmware)
            : base(id) => _firmware = firmware;

        public override IIpcDispatcher Dispatcher => new BatteryDispatcher(this);

        public override void Notified(uint value)
        {
            if (value == InformationChanged)
                _isInformationOld = true;
        }

        public override ulong Refresh()
        {
            var status = _firmware.Read(AcpiValue.Status, 0, out var present);
            if (IsAway(status))
                return Second;
            // A battery that cannot be taken out may have no _STA.
            if (status == Status.Ok && (present & InBay) == 0)
            {
                Take(new Reading(false, BatteryState.Idle, 0, 0, 0));
                _information = null;
                _isInformationOld = true;
                return Period;
            }

            if (_isInformationOld)
            {
                // First, so that a change during the call is not missed.
                _isInformationOld = false;
                status = _firmware.BatteryInformation(out var unit, out var design, out var full, out var warning, out var low, out var cycles,
                    out var model, out var type, out var maker);
                if (status == Status.Ok)
                    _information = new Information(unit == InAmperes, design, full, warning, low, cycles, model, type, maker);
                else
                    _isInformationOld = true;
                if (IsAway(status))
                    return Second;
            }

            status = _firmware.BatteryStatus(out var state, out var rate, out var charge, out var voltage);
            if (status == Status.Ok)
                Take(new Reading(true, (BatteryState)(state & AllStates), charge, rate, voltage));
            return IsAway(status) ? Second : Period;
        }

        public Status Read(out BatteryState state, out uint charge, out uint rate, out uint voltage)
        {
            var reading = _reading;
            state = reading?.State ?? BatteryState.Idle;
            charge = reading?.Charge ?? 0;
            rate = reading?.Rate ?? 0;
            voltage = reading?.Voltage ?? 0;
            return StatusOf(reading);
        }

        public Status Describe(out bool isInAmperes, out uint design, out uint full, out uint warning, out uint low, out uint cycles, out string model,
            out string type, out string maker)
        {
            var known = _information ?? Information.None;
            isInAmperes = known.IsInAmperes;
            design = known.Design;
            full = known.Full;
            warning = known.Warning;
            low = known.Low;
            cycles = known.Cycles;
            model = known.Model;
            type = known.Type;
            maker = known.Maker;
            var status = StatusOf(_reading);
            return status == Status.Ok && known == Information.None ? Status.WouldBlock : status;
        }

        private static Status StatusOf(Reading? reading) => reading == null ? Status.WouldBlock : reading.IsPresent ? Status.Ok : Status.NotFound;

        private void Take(Reading reading)
        {
            var before = _reading;
            _reading = reading;
            if (before != null && before.IsPresent == reading.IsPresent && before.State == reading.State)
                return;
            var state = reading.State;
            Debug.Print("the battery is " + (!reading.IsPresent ? "not there" : (state & BatteryState.Charging) != 0 ? "charging"
                : (state & BatteryState.Discharging) != 0 ? "discharging" : "idle") + ((state & BatteryState.Critical) != 0 ? ", and almost empty" : string.Empty));
        }

        private sealed class Reading
        {
            public Reading(bool isPresent, BatteryState state, uint charge, uint rate, uint voltage)
            {
                IsPresent = isPresent;
                State = state;
                Charge = charge;
                Rate = rate;
                Voltage = voltage;
            }

            public bool IsPresent { get; }

            public BatteryState State { get; }

            public uint Charge { get; }

            public uint Rate { get; }

            public uint Voltage { get; }
        }

        private sealed class Information
        {
            public static readonly Information None = new Information(false, IBattery.Unknown, IBattery.Unknown, IBattery.Unknown, IBattery.Unknown,
                IBattery.Unknown, string.Empty, string.Empty, string.Empty);

            public Information(bool isInAmperes, uint design, uint full, uint warning, uint low, uint cycles, string model, string type, string maker)
            {
                IsInAmperes = isInAmperes;
                Design = design;
                Full = full;
                Warning = warning;
                Low = low;
                Cycles = cycles;
                Model = model;
                Type = type;
                Maker = maker;
            }

            public bool IsInAmperes { get; }

            public uint Design { get; }

            public uint Full { get; }

            public uint Warning { get; }

            public uint Low { get; }

            public uint Cycles { get; }

            public string Model { get; }

            public string Type { get; }

            public string Maker { get; }
        }
    }
}
