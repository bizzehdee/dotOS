#nullable enable
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>What a device's own objects say (#65): its ids, whether it is there, and its resources.</summary>
    internal sealed class DeviceReader
    {
        public const ulong Present = 1 << 0;
        public const ulong Enabled = 1 << 1;
        public const ulong Functioning = 1 << 3;

        private const ulong StatusWithoutMethod = 0x0F;
        private const int MostIds = 8;

        private readonly AmlInterpreter _interpreter;

        public DeviceReader(AmlInterpreter interpreter) => _interpreter = interpreter;

        /// <summary>What the object, or the method, right under <paramref name="node"/> gives; null when there is none, or it fails.</summary>
        public AmlObject? Evaluate(AmlNode node, string name, params AmlObject[] arguments)
        {
            var child = node.Find(name);
            return child == null ? null : _interpreter.Evaluate(child.AliasOf ?? child, arguments).Value;
        }

        public ulong Number(AmlNode node, string name, ulong otherwise) => Evaluate(node, name) is AmlInteger number ? number.Value : otherwise;

        /// <summary>The <c>_HID</c>, then each <c>_CID</c>.</summary>
        public List<string> Ids(AmlNode node)
        {
            var ids = new List<string>();
            Add(ids, Evaluate(node, "_HID"));
            var compatible = Evaluate(node, "_CID");
            Add(ids, compatible);
            for (var i = 0; compatible is AmlPackage package && i < package.Elements.Length; i++)
                Add(ids, package.Elements[i]);
            return ids;
        }

        /// <summary>The <c>_STA</c> flags: all set without the method, <paramref name="failed"/> when it fails.</summary>
        public ulong Status(AmlNode node, ulong failed = 0) => node.Find("_STA") == null ? StatusWithoutMethod : Number(node, "_STA", failed);

        public Resources Resources(AmlNode node, string name = "_CRS") => Devices.Resources.Read(Evaluate(node, name) is AmlBuffer buffer ? buffer.Data : new byte[0]);

        private static void Add(List<string> ids, AmlObject? value)
        {
            var id = DeviceText.Id(value);
            if (id != null && ids.Count < MostIds && !ids.Contains(id))
                ids.Add(id);
        }
    }
}
