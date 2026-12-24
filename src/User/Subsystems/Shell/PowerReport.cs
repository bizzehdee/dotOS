#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.ShellSubsystem
{
    /// <summary>What the <c>power</c> command shows (#67): a line for each battery, adapter, button, lid and thermal zone. Tested on the host.</summary>
    internal static class PowerReport
    {
        private const uint Thousand = 1000;
        private const uint Percent = 100;

        /// <summary>A line about the device that <paramref name="driver"/> publishes as <paramref name="session"/>; null for any other driver's.</summary>
        public static Func<Endpoint, string>? For(string driver) => driver switch
        {
            "acpi-battery" => Battery,
            "acpi-ac" => Adapter,
            "acpi-button" => Button,
            "acpi-thermal" => Zone,
            _ => null,
        };

        private static string Battery(Endpoint session)
        {
            var battery = new BatteryProxy(session);
            var status = battery.Read(out var state, out var charge, out var rate, out var voltage);
            if (status == Status.NotFound)
                return "no battery";
            if (status != Status.Ok)
                return Unread(status);
            var isDescribed = battery.Describe(out var isInAmperes, out _, out var full, out _, out _, out var cycles, out var model, out _, out var maker) == Status.Ok;
            var parts = new List<string>();
            if (isDescribed && charge != IBattery.Unknown && full != IBattery.Unknown && full != 0)
            {
                var percent = (ulong)charge * Percent / full;
                parts.Add((percent > Percent ? Percent : percent).ToString() + "%");
                parts.Add(Thousandths(charge) + " of " + Thousandths(full) + (isInAmperes ? " Ah" : " Wh"));
            }
            else
            {
                parts.Add("charge unknown");
            }

            var flow = (state & BatteryState.Charging) != 0 ? "charging" : (state & BatteryState.Discharging) != 0 ? "discharging" : "idle";
            if (isDescribed && flow != "idle" && rate != IBattery.Unknown && rate != 0)
                flow += " at " + Thousandths(rate) + (isInAmperes ? " A" : " W");
            parts.Add(flow);
            if ((state & BatteryState.Critical) != 0)
                parts.Add("almost empty");
            if (voltage != IBattery.Unknown)
                parts.Add(Thousandths(voltage) + " V");
            if (isDescribed && cycles != IBattery.Unknown)
                parts.Add(cycles.ToString() + " cycles");
            var name = maker.Length == 0 ? model : model.Length == 0 ? maker : maker + " " + model;
            if (name.Length != 0)
                parts.Add(name);
            return string.Join(", ", parts.ToArray());
        }

        private static string Adapter(Endpoint session)
        {
            var status = new AcAdapterProxy(session).Read(out var isOnline);
            return status != Status.Ok ? Unread(status) : isOnline ? "plugged in" : "not plugged in";
        }

        private static string Button(Endpoint session)
        {
            var status = new ButtonProxy(session).Read(out var kind, out var presses, out var isClosed);
            if (status != Status.Ok)
                return Unread(status);
            if (kind == ButtonKind.Lid)
                return isClosed ? "lid closed" : "lid open";
            return (kind == ButtonKind.Sleep ? "sleep" : "power") + " button, pressed " + presses.ToString() + (presses == 1 ? " time" : " times");
        }

        private static string Zone(Endpoint session)
        {
            var status = new ThermalZoneProxy(session).Read(out var state, out var temperature, out var passive, out var hot, out var critical, out var fans);
            if (status != Status.Ok)
                return Unread(status);
            var line = (temperature == 0 ? "temperature unknown" : Celsius(temperature)) + state switch
            {
                ThermalState.Passive => ", warm",
                ThermalState.Hot => ", hot",
                ThermalState.Critical => ", critically hot",
                _ => string.Empty,
            };
            line += ", fan levels on: " + ((ulong)fans).ToString();
            var limits = Limit("passive", passive) + Limit("hot", hot) + Limit("critical", critical);
            return limits.Length == 0 ? line : line + ", limits:" + limits;
        }

        private static string Limit(string name, uint tenths) => tenths == 0 ? string.Empty : " " + name + " " + Celsius(tenths);

        private static string Unread(Status status) => status == Status.WouldBlock ? "not read yet" : "failed: status " + ((ulong)status).ToString();

        // Such as mWh as Wh, with one decimal.
        private static string Thousandths(uint value) => (value / Thousand).ToString() + "." + (value % Thousand / Percent).ToString();

        private static string Celsius(uint tenths)
        {
            const int freezing = 2732;
            var value = (int)tenths - freezing;
            var size = value < 0 ? -value : value;
            return (value < 0 ? "-" : string.Empty) + (size / 10).ToString() + "." + (size % 10).ToString() + " C";
        }
    }
}
