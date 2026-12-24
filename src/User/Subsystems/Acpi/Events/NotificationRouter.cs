#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;

namespace DotKernel.AcpiSubsystem.Events
{
    /// <summary>What the router asks of Device (#66); a device goes by its <see cref="FoundDevice.Name"/>.</summary>
    internal interface IDeviceEvents
    {
        void Report(List<FoundDevice> found);

        void Notify(string name, ulong value);

        /// <summary>Has a host bridge's driver look at a slot.</summary>
        void CheckSlot(string bridge, uint bus, uint device);

        /// <summary>Returns once nobody uses what is in the slot; false when that failed.</summary>
        bool EjectSlot(string bridge, uint bus, uint device);

        /// <summary>The same for a device; <paramref name="surprise"/> when it has gone already.</summary>
        bool Eject(string name, bool surprise);
    }

    /// <summary>
    /// What each notification means (#66; ACPI 6.x, "Device Object Notifications"): 0 and 1 that devices came or went, 3 that one is
    /// to be ejected; anything else is for the device's driver.
    /// </summary>
    internal sealed class NotificationRouter
    {
        /// <summary>A press, on a fixed button as on a button device.</summary>
        public const ulong Pressed = 0x80;

        private const ulong BusCheck = 0;
        private const ulong DeviceCheck = 1;
        private const ulong EjectRequest = 3;

        // What _OST is told (ACPI 6.x, "_OST").
        private const ulong Succeeded = 0;
        private const ulong Failed = 1;

        private const int MostSlots = 256;
        private const ulong DeviceMask = 0x1F;

        private readonly AmlInterpreter _interpreter;
        private readonly DeviceReader _reader;
        private readonly Func<List<FoundDevice>> _find;
        private readonly Action<string> _log;
        private List<FoundDevice> _found;

        /// <param name="find">Reads the namespace's devices anew.</param>
        public NotificationRouter(AmlInterpreter interpreter, Func<List<FoundDevice>> find, Action<string> log)
        {
            _interpreter = interpreter;
            _reader = new DeviceReader(interpreter);
            _find = find;
            _log = log;
            _found = find();
        }

        public List<FoundDevice> Found => _found;

        public void Route(Notice notice, IDeviceEvents devices)
        {
            _log("notify " + (notice.Node == null ? notice.Name : notice.Node.ToString()) + " " + notice.Value.ToString());
            if (notice.Node == null)
                devices.Notify(notice.Name, notice.Value);
            else if (notice.Node.IsRemoved)
                return;
            else if (notice.Value is BusCheck or DeviceCheck)
                Check(notice.Node, notice.Value, devices);
            else if (notice.Value == EjectRequest)
                Eject(notice.Node, devices);
            else if (FoundAt(notice.Node) is FoundDevice device)
                devices.Notify(device.Name, notice.Value);
            else
                _log("no driver can have a notification of " + notice.Node);
        }

        private void Check(AmlNode node, ulong value, IDeviceEvents devices)
        {
            var isDone = CheckSlots(node, isDeep: value == BusCheck, devices);
            // A dock's devices are there only once it was told that the system takes them (ACPI 6.x, "_DCK").
            if (!isDone && (!IsDock(node) || (_reader.Status(node) & DeviceReader.Present) == 0 || Tell(node, "_DCK", 1)))
            {
                ReadAgain(devices);
                isDone = true;
            }

            Answer(node, value, isDone);
        }

        // False when it has no PCI slots.
        private bool CheckSlots(AmlNode node, bool isDeep, IDeviceEvents devices)
        {
            var seen = new List<ulong>();
            var pending = new List<AmlNode> { node };
            var isPci = HostBridgeOf(node) != null && (FoundAt(node)?.Window != null || node.Find("_ADR") != null);
            for (var at = 0; isPci && at < pending.Count && seen.Count < MostSlots; at++)
            {
                if (TryPlace(pending[at], out var bridge, out var bus, out var device) && !seen.Contains((ulong)bus << 8 | device))
                {
                    seen.Add((ulong)bus << 8 | device);
                    devices.CheckSlot(bridge, bus, device);
                }

                for (var i = 0; isDeep && i < pending[at].ChildCount; i++)
                {
                    var child = pending[at].Child(i);
                    if (child.AliasOf == null && child.Type == AmlType.Device && child.Find("_ADR") != null)
                        pending.Add(child);
                }
            }

            return isPci;
        }

        private void ReadAgain(IDeviceEvents devices)
        {
            var before = _found;
            _found = _find();
            for (var i = before.Count - 1; i >= 0; i--)
            {
                var isThere = false;
                foreach (var device in _found)
                    isThere |= device.Path == before[i].Path;
                if (!isThere)
                    devices.Eject(before[i].Name, surprise: true);
            }

            devices.Report(_found);
        }

        private void Eject(AmlNode node, IDeviceEvents devices)
        {
            bool isFree;
            if (TryPlace(node, out var bridge, out var bus, out var slot))
            {
                isFree = devices.EjectSlot(bridge, bus, slot);
            }
            else
            {
                isFree = true;
                // From the last found, so that what is below another goes before it.
                for (var i = _found.Count - 1; i >= 0 && isFree; i--)
                {
                    if (!GoesWith(_found[i].Node, node))
                        continue;
                    isFree = devices.Eject(_found[i].Name, surprise: false);
                    if (isFree)
                        _found.RemoveAt(i);
                }
            }

            if (!isFree)
                _log(node + " is still in use and is not ejected");
            else if (IsDock(node))
                Tell(node, "_DCK", 0);
            if (isFree && node.Find("_LCK") != null)
                Tell(node, "_LCK", 0);
            var isDone = isFree && (node.Find("_EJ0") == null || Tell(node, "_EJ0", 1));
            if (isDone)
                _log("ejected " + node);
            Answer(node, EjectRequest, isDone);
        }

        // Whether `node` is `ejected`, below it, or says with _EJD that it leaves with it.
        private bool GoesWith(AmlNode? node, AmlNode ejected)
        {
            for (var at = node; at != null; at = at.Parent)
            {
                if (at == ejected || (_reader.Evaluate(at, "_EJD") is AmlString name && _interpreter.Find(name.ToString()) == ejected))
                    return true;
            }

            return false;
        }

        // Runs a method that is told `value`. False when it fails, or answers 0 to _DCK.
        private bool Tell(AmlNode node, string name, ulong value)
        {
            var method = node.Find(name)!;
            var result = _interpreter.Evaluate(method.AliasOf ?? method, new AmlInteger(value));
            if (result.Error == AmlError.None)
                return name != "_DCK" || value == 0 || !(result.Value is AmlInteger { Value: 0 });
            _log(node + "." + name + " failed: " + AmlErrors.Describe(result.Error));
            return false;
        }

        private void Answer(AmlNode node, ulong what, bool isDone)
        {
            if (!node.IsRemoved && node.Find("_OST") != null)
                _reader.Evaluate(node, "_OST", new AmlInteger(what), new AmlInteger(isDone ? Succeeded : Failed), new AmlBuffer(new byte[0]));
        }

        private static bool IsDock(AmlNode node) => node.Find("_DCK") != null;

        // Which slot of which host bridge the node is about; false when it is not a PCI device.
        private bool TryPlace(AmlNode node, out string bridge, out uint bus, out uint device)
        {
            var host = HostBridgeOf(node);
            bridge = host?.Name ?? string.Empty;
            bus = device = 0;
            if (host == null || host.Node == node || node.Find("_ADR") == null || !_interpreter.TryFindFunction(node, out var function))
                return false;
            bus = (uint)(function >> 20 & AmlPci.MaxBus);
            device = (uint)(function >> 15 & DeviceMask);
            return true;
        }

        private FoundDevice? HostBridgeOf(AmlNode node)
        {
            for (AmlNode? at = node; at != null; at = at.Parent)
            {
                if (FoundAt(at) is { Window: not null } bridge)
                    return bridge;
            }

            return null;
        }

        private FoundDevice? FoundAt(AmlNode node)
        {
            foreach (var device in _found)
            {
                if (device.Node == node)
                    return device;
            }

            return null;
        }
    }
}
