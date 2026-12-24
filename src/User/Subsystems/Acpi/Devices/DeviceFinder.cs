#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Events;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>
    /// The devices of the namespace (#65), once it is initialised: those that are present and enabled and have an id, and the thermal
    /// zones (#67), which are no devices there but have a driver here. What the kernel or
    /// this subsystem drives is left out, and so are motherboard resources, which only say that addresses are in use.
    /// </summary>
    internal sealed class DeviceFinder
    {
        private const string PciExpressHost = "PNP0A08";
        private const string PciHost = "PNP0A03";
        private const string KeyboardPrefix = "PNP03";
        private const string MousePrefix = "PNP0F";
        private const string ThermalZone = "thermal-zone";
        private const ulong BusBytes = 1UL << 20;
        private const ulong MostBus = 0xFF;

        // The interrupt links, motherboard resources, the HPET, the Embedded Controller, processors and their containers.
        private static readonly string[] s_leftOut = { "PNP0C0F", "PNP0C01", "PNP0C02", "PNP0103", "PNP0C09", "ACPI0007", "ACPI0010" };

        private readonly AmlInterpreter _interpreter;
        private readonly DeviceReader _reader;
        private readonly IsaInterrupts _isa;
        private readonly PciRoutes _routes;
        private readonly EcamWindow[] _windows;
        private readonly Action<string> _log;

        // The host bridges read so far: they are set up once, not each time that the devices are read again.
        private readonly List<FoundDevice> _bridges = new List<FoundDevice>();

        /// <param name="madt">The MADT; null without one.</param>
        /// <param name="windows">The MCFG's windows.</param>
        /// <param name="isPc">Whether the machine has I/O APICs, where PCI pins arrive active low.</param>
        public DeviceFinder(AmlInterpreter interpreter, byte[]? madt, EcamWindow[] windows, bool isPc, Action<string> log)
        {
            _interpreter = interpreter;
            _reader = new DeviceReader(interpreter);
            _isa = new IsaInterrupts(madt);
            _routes = new PciRoutes(interpreter, _reader, _isa, isActiveLow: isPc, log);
            _windows = windows;
            _log = log;
            // The routes and links are those of the I/O APICs from here on, not those of the old PIC.
            const ulong ioApic = 1;
            var model = interpreter.Find("\\_PIC");
            if (isPc && model != null)
                interpreter.Evaluate(model, new AmlInteger(ioApic));
        }

        public List<FoundDevice> Find()
        {
            var found = new List<FoundDevice>();
            var pending = new List<AmlNode> { _interpreter.Names.Root };
            var hasBridge = false;
            for (var at = 0; at < pending.Count; at++)
            {
                var node = pending[at];
                if (node.Type == AmlType.Device && !_interpreter.Names.IsPredefined(node))
                {
                    var status = _reader.Status(node);
                    if ((status & (DeviceReader.Present | DeviceReader.Functioning)) == 0)
                        continue;
                    const ulong usable = DeviceReader.Present | DeviceReader.Enabled;
                    var device = (status & usable) == usable ? Read(node) : null;
                    if (device != null)
                        found.Add(device);
                    hasBridge |= device?.Window != null;
                }
                else if (node.Type == AmlType.ThermalZone)
                {
                    found.Add(new FoundDevice(node.ToString(), new List<string>(), null, new Resources()) { Node = node, Bus = ThermalZone });
                }

                for (var i = 0; i < node.ChildCount; i++)
                {
                    if (node.Child(i).AliasOf == null && node.Child(i).Object is AmlScopeObject)
                        pending.Add(node.Child(i));
                }
            }

            JoinMouse(found);
            // Broken firmware code must not cost the machine every PCI device.
            for (var i = 0; !hasBridge && i < _windows.Length; i++)
            {
                _log("no host bridge in the namespace; using the MCFG's segment " + _windows[i].Segment.ToString());
                found.Add(new FoundDevice("MCFG." + i.ToString(), new List<string>(), null, new Resources()) { Window = _windows[i] });
            }

            return found;
        }

        private FoundDevice? Read(AmlNode node)
        {
            var ids = _reader.Ids(node);
            if (ids.Count == 0)
                return null;
            foreach (var id in s_leftOut)
            {
                if (ids.Contains(id))
                    return null;
            }

            var resources = _reader.Resources(node);
            var events = ids.Contains(EventDevice.Id) ? EventDevice.Read(node, resources.Interrupts) : null;
            for (var i = 0; i < resources.Interrupts.Count; i++)
                resources.Interrupts[i] = _isa.Map(resources.Interrupts[i]);
            var device = new FoundDevice(node.ToString(), ids, DeviceText.Uid(_reader.Evaluate(node, "_UID")), resources) { Node = node, Events = events };
            var isExpress = ids.Contains(PciExpressHost);
            return isExpress || ids.Contains(PciHost) ? ReadBridge(node, device, isExpress) : device;
        }

        private FoundDevice? ReadBridge(AmlNode node, FoundDevice device, bool isExpress)
        {
            foreach (var known in _bridges)
            {
                if (known.Node == node)
                    return known;
            }

            var segment = _reader.Number(node, "_SEG", 0);
            var first = _reader.Number(node, "_BBN", 0);
            var last = MostBus;
            foreach (var buses in device.Resources.Buses)
            {
                first = buses.First;
                last = buses.First + buses.Count - 1;
                break;
            }

            foreach (var window in _windows)
            {
                if (window.Segment != segment || first < window.FirstBus || first > window.LastBus)
                    continue;
                if (last > window.LastBus)
                    last = window.LastBus;
                device.Window = new EcamWindow(window.BaseAddress, window.Segment, (byte)first, (byte)last);
                break;
            }

            if (device.Window == null)
            {
                _log("the PCI host bridge " + device.Path + " has no configuration window in the MCFG");
                return null;
            }

            if (isExpress)
            {
                var control = PcieControl.Take(_reader, node);
                device.HasNativeHotPlug = (control & PcieControl.HotPlug) != 0;
                _log("the firmware hands over of " + device.Path + ":" + Name(control, PcieControl.HotPlug, " hot-plug") + Name(control, PcieControl.Pme, " PME")
                    + Name(control, PcieControl.Aer, " AER") + Name(control, PcieControl.Capability, " capability") + (control == 0 ? " nothing" : string.Empty));
            }

            device.Routes = _routes.Read(node);
            _bridges.Add(device);
            return device;
        }

        private static string Name(uint control, uint bit, string name) => (control & bit) == 0 ? string.Empty : name;

        // The firmware describes the keyboard and the mouse as two devices, but both are behind the i8042, which has one driver.
        private static void JoinMouse(List<FoundDevice> found)
        {
            FoundDevice? keyboard = null;
            foreach (var device in found)
            {
                if (keyboard == null && HasPrefix(device, KeyboardPrefix))
                    keyboard = device;
            }

            for (var i = found.Count - 1; keyboard != null && i >= 0; i--)
            {
                // One with registers of its own is another kind of mouse.
                if (!HasPrefix(found[i], MousePrefix) || found[i].Resources.Ports.Count != 0 || found[i].Resources.Memory.Count != 0)
                    continue;
                foreach (var interrupt in found[i].Resources.Interrupts)
                    keyboard.Resources.Interrupts.Add(interrupt);
                found.RemoveAt(i);
            }
        }

        private static bool HasPrefix(FoundDevice device, string prefix)
        {
            foreach (var id in device.Ids)
            {
                if (id.StartsWith(prefix))
                    return true;
            }

            return false;
        }
    }
}
