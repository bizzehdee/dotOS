#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Devices;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>Tells Device of the firmware's devices (#65), in numbers: Device checks and carves each resource.</summary>
    internal sealed class DeviceReporter
    {
        private const ulong BusBytes = 1UL << 20;

        private readonly DeviceManagerProxy _devices;
        private readonly Func<FoundDevice, Endpoint> _lend;
        private readonly Action<string> _log;

        /// <param name="lend">The handle for a device's driver (#67); not valid when it needs none.</param>
        public DeviceReporter(DeviceManagerProxy devices, Func<FoundDevice, Endpoint> lend, Action<string> log)
        {
            _lend = lend;
            _devices = devices;
            _log = log;
        }

        public void Report(List<FoundDevice> found)
        {
            var reported = 0;
            var known = 0;
            foreach (var device in found)
            {
                var status = _devices.ReportChild(0, device.Keys(), out var node);
                if (status == Status.AlreadyExists)
                {
                    known++;
                }
                else if (status != Status.Ok)
                {
                    _log("Device did not take " + device.Path + ": " + ((ulong)status).ToString());
                }
                else if (!TryDescribe(node, device))
                {
                    // Such as the serial port that the kernel logs to.
                    _log(device.Path + " is not reported: its registers are in use");
                    _devices.RemoveNode(node, false);
                }
                else
                {
                    Lend(node, device);
                    _devices.CommitChild(node);
                    reported++;
                }
            }

            _log("reported " + reported.ToString() + " devices" + (known == 0 ? string.Empty : "; Device had " + known.ToString() + " already"));
        }

        private void Lend(ulong node, FoundDevice device)
        {
            var handle = _lend(device);
            if (!handle.IsValid)
                return;
            // Device has a copy of its own.
            var status = _devices.AddResource(node, new Capability(handle.Handle), ResourceKind.FirmwareObjects, 0);
            handle.Close();
            if (status != Status.Ok)
                _log("Device did not take the handle of " + device.Path + ": " + ((ulong)status).ToString());
        }

        // False when it cannot have its registers, without which a driver can do nothing. Device logs what it refuses.
        private bool TryDescribe(ulong node, FoundDevice device)
        {
            var has = true;
            byte index = 0;
            if (device.Window is EcamWindow window)
            {
                has &= Describe(node, ResourceKind.Mmio, window.BaseAddress + window.FirstBus * BusBytes, (ulong)(window.LastBus - window.FirstBus + 1) * BusBytes, 0, 0);
                has &= Describe(node, ResourceKind.BusRange, window.FirstBus, window.LastBus, 0, 0);
                if (device.HasNativeHotPlug)
                    has &= Describe(node, ResourceKind.NativeHotPlug, 0, 0, 0, 0);
                foreach (var route in device.Routes)
                {
                    _devices.RouteInterrupt(node, route.Bus << 8 | route.Device << 3 | route.Pin, route.Interrupt.Line, route.Interrupt.IsLevel,
                        route.Interrupt.IsActiveLow);
                }

                // Its other resources are for the devices behind it, or for the configuration space that the window replaces.
                return has;
            }

            foreach (var ports in device.Resources.Ports)
                has &= Describe(node, ResourceKind.IoPorts, ports.First, ports.Count, 0, index++);
            index = 0;
            foreach (var memory in device.Resources.Memory)
                has &= Describe(node, ResourceKind.Mmio, memory.First, memory.Count, 0, index++);
            index = 0;
            foreach (var interrupt in device.Resources.Interrupts)
            {
                var isShared = interrupt.IsShared && interrupt.IsLevel;
                Describe(node, ResourceKind.Irq, interrupt.Line, interrupt.IsLevel ? 1UL : 0,
                    (interrupt.IsActiveLow ? IrqCarveFlags.ActiveLow : 0) | (isShared ? IrqCarveFlags.Shared : 0), index++);
            }

            if (device.Resources.Pins.Count != 0 || device.Resources.SerialBuses != 0)
            {
                _log(device.Path + " also uses " + (device.Resources.Pins.Count == 0 ? string.Empty : "GPIO pins " + string.Join(", ", device.Resources.Pins.ToArray()) + " ")
                    + (device.Resources.SerialBuses == 0 ? string.Empty : "a serial bus ") + "that no driver gives it");
            }

            return has;
        }

        private bool Describe(ulong node, ResourceKind kind, ulong a, ulong b, ulong c, byte index) => _devices.DescribeResource(node, kind, a, b, c, index) == Status.Ok;
    }
}
