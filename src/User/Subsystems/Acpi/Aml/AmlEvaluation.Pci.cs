#nullable enable
using System.Collections.Generic;

namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>
    /// The address of a register in PCI configuration space, as the kernel takes it (#63):
    /// segment &lt;&lt; 28 | bus &lt;&lt; 20 | device &lt;&lt; 15 | function &lt;&lt; 12 | register.
    /// </summary>
    internal static class AmlPci
    {
        public const ulong FunctionBytes = 4096;
        public const ulong MaxSegment = 0xFFFF;
        public const ulong MaxBus = 0xFF;
        public const ulong MaxDevice = 31;
        public const ulong MaxFunction = 7;

        public static ulong Function(ulong segment, ulong bus, ulong device, ulong function) => segment << 28 | bus << 20 | device << 15 | function << 12;
    }

    /// <summary>Which PCI function a region in configuration space belongs to (#63), found as ACPICA does.</summary>
    internal sealed partial class AmlEvaluation
    {
        // PNP0A03 and PNP0A08, PCI and PCI Express host bridges, as EISAID makes them integers.
        private const ulong PciHostBridge = 0x030A_D041;
        private const ulong PciExpressHostBridge = 0x080A_D041;

        private const ulong HeaderTypeRegister = 0x0E;
        private const ulong HeaderTypeMask = 0x7F;
        private const ulong PciBridge = 1;
        private const ulong CardBusBridge = 2;
        private const ulong SecondaryBusRegister = 0x19;

        private bool TryPciAddress(AmlRegion region, ulong register, int bytes, out ulong address)
        {
            address = 0;
            if (register > AmlPci.FunctionBytes - (ulong)bytes)
                return Fail(AmlError.RegionLimit) != null;
            if (!region.HasFunction)
            {
                if (!TryFindFunction(region, out var function))
                    return false;
                region.Function = function;
                region.HasFunction = true;
            }

            address = region.Function + register;
            return true;
        }

        // The bus behind a bridge: a host bridge's own, or the one the hardware has under a bridge below it.
        internal bool TryFindBus(AmlNode bridge, out ulong bus)
        {
            bus = 0;
            if (!TryIsHostBridge(bridge, out var isHost))
                return false;
            if (isHost)
                return TryChildNumber(bridge, "_BBN", out bus, out _) && bus <= AmlPci.MaxBus;
            var place = new AmlRegion(AmlSpace.PciConfig) { Node = bridge };
            if (!TryFindFunction(place, out var function))
                return false;
            bus = function >> 20 & AmlPci.MaxBus;
            return TryPassBridge(place, function, ref bus);
        }

        // Where `node`, a device below a host bridge, is on PCI.
        internal bool TryFindFunction(AmlNode node, out ulong function) => TryFindFunction(new AmlRegion(AmlSpace.PciConfig) { Node = node }, out function);

        // The host bridge's _SEG and _BBN say where its buses start; then each device's _ADR on the way down, with the bus
        // number the hardware has under each bridge that is passed.
        private bool TryFindFunction(AmlRegion region, out ulong function)
        {
            function = 0;
            var way = new List<AmlNode>();
            AmlNode? host = null;
            for (var node = region.Node; node != null && host == null; node = node.Parent)
            {
                if (node.Type != AmlType.Device)
                    continue;
                if (!TryIsHostBridge(node, out var isHost))
                    return false;
                if (isHost)
                    host = node;
                else
                    way.Add(node);
            }

            ulong segment = 0, bus = 0;
            if (host != null)
            {
                if (!TryChildNumber(host, "_SEG", out segment, out _) || !TryChildNumber(host, "_BBN", out bus, out _))
                    return false;
                // A region of the host bridge's own.
                if (way.Count == 0)
                    way.Add(host);
            }

            if (way.Count == 0)
                return Fail(AmlError.OperandType) != null;
            var isBelow = false;
            ulong device = 0, number = 0;
            for (var i = way.Count - 1; i >= 0; i--)
            {
                if (!TryChildNumber(way[i], "_ADR", out var place, out var hasPlace))
                    return false;
                if (!hasPlace)
                    continue;
                if (isBelow && !TryPassBridge(region, AmlPci.Function(segment, bus, device, number), ref bus))
                    return false;
                device = place >> 16 & 0xFFFF;
                number = place & 0xFFFF;
                isBelow = true;
                if (segment > AmlPci.MaxSegment || bus > AmlPci.MaxBus || device > AmlPci.MaxDevice || number > AmlPci.MaxFunction)
                    return Fail(AmlError.OperandValue) != null;
            }

            if (segment > AmlPci.MaxSegment || bus > AmlPci.MaxBus)
                return Fail(AmlError.OperandValue) != null;
            function = AmlPci.Function(segment, bus, device, number);
            return true;
        }

        // Past `function`: the bus behind it when it is a bridge, otherwise the same one.
        private bool TryPassBridge(AmlRegion region, ulong function, ref ulong bus)
        {
            if (!TryPciByte(region, function + HeaderTypeRegister, out var type))
                return false;
            type &= HeaderTypeMask;
            return type != PciBridge && type != CardBusBridge || TryPciByte(region, function + SecondaryBusRegister, out bus);
        }

        private bool TryPciByte(AmlRegion region, ulong address, out ulong value)
        {
            value = 0;
            var error = _host.AccessRegion(region, address, 1, write: false, ref value);
            return error == AmlError.None || Fail(error) != null;
        }

        private bool TryIsHostBridge(AmlNode node, out bool isHost)
        {
            isHost = false;
            foreach (var name in new[] { "_HID", "_CID" })
            {
                if (!TryChild(node, name, out var id))
                    return false;
                isHost |= IsHostBridge(id);
                for (var i = 0; id is AmlPackage ids && i < ids.Elements.Length; i++)
                    isHost |= IsHostBridge(ids.Elements[i]);
            }

            return true;
        }

        private static bool IsHostBridge(AmlObject? id) => id switch
        {
            AmlInteger number => number.Value is PciHostBridge or PciExpressHostBridge,
            AmlString text => text.ToString() is "PNP0A03" or "PNP0A08",
            _ => false,
        };

        private bool TryChildNumber(AmlNode node, string name, out ulong value, out bool exists)
        {
            value = 0;
            exists = false;
            if (!TryChild(node, name, out var found))
                return false;
            exists = found != null;
            return found == null || AmlConvert.TryInteger(found, Width, isExplicit: false, out value) || Fail(AmlError.OperandType) != null;
        }

        // What a name right under `node` gives, null when there is none.
        private bool TryChild(AmlNode node, string name, out AmlObject? value)
        {
            var child = node.Find(name);
            child = child?.AliasOf ?? child;
            value = null;
            if (child == null)
                return true;
            value = !(child.Object is AmlMethod method) ? Read(child)
                : method.Arguments == 0 ? Call(child, method, new AmlObject[0])
                : Fail(AmlError.OperandValue);
            return value != null;
        }
    }
}
