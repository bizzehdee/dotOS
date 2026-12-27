#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Acpi
{
    /// <summary>
    /// One thermal zone (#67; ACPI 6.x, "Thermal Management"). Everything is read anew each time, since the firmware may move the limits.
    /// The fans of a level run while the temperature is at or above its limit, and all of them when it cannot be told.
    /// </summary>
    internal sealed class ThermalZone : WatchedDevice, IThermalZone
    {
        // Tenths of a kelvin: outside -50 to 200 °C a sensor, or the code that reads it, is broken.
        private const ulong Coldest = 2232;
        private const ulong Hottest = 4732;

        private const ulong DefaultPeriod = 10 * Second;
        private const ulong LongestPeriod = 60 * Second;
        private const ulong PeriodUnit = Second / 10;

        private readonly IAcpiDevice _firmware;
        private volatile Reading? _reading;

        public ThermalZone(ulong id, IAcpiDevice firmware)
            : base(id) => _firmware = firmware;

        public override IIpcDispatcher Dispatcher => new ThermalZoneDispatcher(this);

        public override ulong Refresh()
        {
            var isAway = false;
            var temperature = Temperature(AcpiValue.Temperature, 0, ref isAway);
            var passive = Temperature(AcpiValue.PassiveLimit, 0, ref isAway);
            var hot = Temperature(AcpiValue.HotLimit, 0, ref isAway);
            var critical = Temperature(AcpiValue.CriticalLimit, 0, ref isAway);
            var period = ReadOr(_firmware, AcpiValue.PollPeriod, 0, 0, ref isAway);
            var limits = new uint[AcpiObjects.FanLevels];
            var hasLevel = new bool[AcpiObjects.FanLevels];
            for (byte level = 0; level < AcpiObjects.FanLevels; level++)
            {
                var status = _firmware.Read(AcpiValue.FanLimit, level, out var limit);
                isAway |= IsAway(status);
                hasLevel[level] = status != Status.NotFound;
                limits[level] = status == Status.Ok ? Sensible(limit) : 0;
            }

            // Half a reading says nothing about the temperature.
            if (isAway)
                return Second;
            byte running = 0;
            for (byte level = 0; level < AcpiObjects.FanLevels; level++)
            {
                if (!hasLevel[level])
                    continue;
                // The same when it is the limit that cannot be told.
                var isWanted = temperature == 0 || limits[level] == 0 || temperature >= limits[level];
                var status = _firmware.WantFans(level, isWanted);
                if (IsAway(status))
                    return Second;
                if (isWanted && status == Status.Ok)
                    running++;
            }

            var state = temperature == 0 ? ThermalState.Unknown : IsReached(temperature, critical) ? ThermalState.Critical
                : IsReached(temperature, hot) ? ThermalState.Hot : IsReached(temperature, passive) ? ThermalState.Passive : ThermalState.Normal;
            Take(new Reading(state, temperature, passive, hot, critical, running));
            if (period == 0)
                return DefaultPeriod;
            return period >= LongestPeriod / PeriodUnit ? LongestPeriod : period * PeriodUnit < Second ? Second : period * PeriodUnit;
        }

        public Status Read(out ThermalState state, out uint temperature, out uint passive, out uint hot, out uint critical, out byte fanLevels)
        {
            var reading = _reading;
            state = reading?.State ?? ThermalState.Unknown;
            temperature = reading?.Temperature ?? 0;
            passive = reading?.Passive ?? 0;
            hot = reading?.Hot ?? 0;
            critical = reading?.Critical ?? 0;
            fanLevels = reading?.FanLevels ?? 0;
            return reading == null ? Status.WouldBlock : Status.Ok;
        }

        private static bool IsReached(uint temperature, uint limit) => limit != 0 && temperature >= limit;

        // 0 for none, or none that makes sense.
        private uint Temperature(AcpiValue what, byte index, ref bool isAway) => Sensible(ReadOr(_firmware, what, index, 0, ref isAway));

        private static uint Sensible(ulong value) => value is >= Coldest and <= Hottest ? (uint)value : 0;

        private void Take(Reading reading)
        {
            var before = _reading;
            _reading = reading;
            if (before != null && before.State == reading.State && before.FanLevels == reading.FanLevels)
                return;
            TellWatchers();
            var at = reading.Temperature == 0 ? string.Empty : " at " + Celsius(reading.Temperature);
            Debug.Print("the thermal zone is " + reading.State switch
            {
                ThermalState.Normal => "normal",
                ThermalState.Passive => "warm: the processors should be slowed",
                ThermalState.Hot => "hot: the machine should sleep",
                ThermalState.Critical => "critically hot: the machine should be shut down",
                _ => "of unknown temperature",
            } + at + ", fan levels on: " + ((ulong)reading.FanLevels).ToString());
        }

        private static string Celsius(uint tenths)
        {
            const int freezing = 2732;
            var value = (int)tenths - freezing;
            var size = value < 0 ? -value : value;
            return (value < 0 ? "-" : string.Empty) + (size / 10).ToString() + "." + (size % 10).ToString() + " C";
        }

        private sealed class Reading
        {
            public Reading(ThermalState state, uint temperature, uint passive, uint hot, uint critical, byte fanLevels)
            {
                State = state;
                Temperature = temperature;
                Passive = passive;
                Hot = hot;
                Critical = critical;
                FanLevels = fanLevels;
            }

            public ThermalState State { get; }

            public uint Temperature { get; }

            public uint Passive { get; }

            public uint Hot { get; }

            public uint Critical { get; }

            public byte FanLevels { get; }
        }
    }
}
