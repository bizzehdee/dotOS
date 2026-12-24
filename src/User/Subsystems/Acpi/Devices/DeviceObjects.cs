#nullable enable
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.Interfaces;

namespace DotKernel.AcpiSubsystem.Devices
{
    /// <summary>
    /// What a device's driver may ask of it (#67): the objects named here and no others, so that no driver can run firmware code that is
    /// not meant for it. <see cref="Status.NotFound"/> when the device does not have the object; <see cref="Status.WrongType"/> when it fails or
    /// gives something else.
    /// </summary>
    internal sealed class DeviceObjects
    {
        // _BIX puts its revision first and the cycles in the middle; _BIF has neither (ACPI 6.x, "_BIF", "_BIX").
        private const int ExtendedTexts = 16;
        private const int Texts = 9;

        private static readonly string[] s_offered = { "_BST", "_PSR", "_LID", "_TMP" };

        private readonly AmlInterpreter _interpreter;
        private readonly DeviceReader _reader;

        public DeviceObjects(AmlInterpreter interpreter)
        {
            _interpreter = interpreter;
            _reader = new DeviceReader(interpreter);
        }

        /// <summary>Whether a driver has anything to ask of <paramref name="node"/>.</summary>
        public static bool Has(AmlNode node)
        {
            foreach (var name in s_offered)
            {
                if (node.Find(name) != null)
                    return true;
            }

            return false;
        }

        public Status Read(AmlNode node, AcpiValue what, byte index, out ulong value)
        {
            value = 0;
            var name = Name(what, index);
            if (name == null)
                return Status.InvalidArgument;
            if (node.Find(name) == null)
                return Status.NotFound;
            if (!(_reader.Evaluate(node, name) is AmlInteger number))
                return Status.WrongType;
            value = number.Value;
            return Status.Ok;
        }

        public Status BatteryStatus(AmlNode node, out uint state, out uint rate, out uint charge, out uint voltage)
        {
            var status = ReadPackage(node, "_BST", 4, out var values);
            state = Number(values, 0);
            rate = Number(values, 1);
            charge = Number(values, 2);
            voltage = Number(values, 3);
            return status == Status.Ok && state == AcpiObjects.Unknown ? Status.WrongType : status;
        }

        public Status BatteryInformation(AmlNode node, out uint unit, out uint design, out uint full, out uint warning, out uint low, out uint cycles,
            out string model, out string type, out string maker)
        {
            // Firmware may have a _BIX that does not work next to a _BIF that does.
            var first = 1;
            var texts = ExtendedTexts;
            var status = ReadPackage(node, "_BIX", ExtendedTexts + 4, out var values);
            if (status != Status.Ok)
            {
                first = 0;
                texts = Texts;
                var older = ReadPackage(node, "_BIF", Texts + 4, out values);
                status = older == Status.NotFound ? status : older;
            }

            unit = Number(values, first);
            design = Number(values, first + 1);
            full = Number(values, first + 2);
            warning = Number(values, first + 5);
            low = Number(values, first + 6);
            cycles = first == 0 ? AcpiObjects.Unknown : Number(values, 8);
            model = Text(values, texts);
            type = Text(values, texts + 2);
            maker = Text(values, texts + 3);
            return status;
        }

        // Null for what may not be asked.
        private static string? Name(AcpiValue what, byte index)
        {
            if (what == AcpiValue.FanLimit)
                return index < AcpiObjects.FanLevels ? "_AC" + ((ulong)index).ToString() : null;
            return index != 0 ? null : what switch
            {
                AcpiValue.Status => "_STA",
                AcpiValue.AcOnline => "_PSR",
                AcpiValue.LidOpen => "_LID",
                AcpiValue.Temperature => "_TMP",
                AcpiValue.CriticalLimit => "_CRT",
                AcpiValue.HotLimit => "_HOT",
                AcpiValue.PassiveLimit => "_PSV",
                AcpiValue.PollPeriod => "_TZP",
                _ => null,
            };
        }

        private Status ReadPackage(AmlNode node, string name, int elements, out AmlPackage? values)
        {
            values = null;
            if (node.Find(name) == null)
                return Status.NotFound;
            if (!(_reader.Evaluate(node, name) is AmlPackage package) || package.Elements.Length < elements)
                return Status.WrongType;
            values = package;
            return Status.Ok;
        }

        private uint Number(AmlPackage? values, int index) =>
            values != null && _interpreter.Element(values, index).Value is AmlInteger { Value: <= uint.MaxValue } number ? (uint)number.Value : AcpiObjects.Unknown;

        private string Text(AmlPackage? values, int index) => values == null ? string.Empty : DeviceText.Shown(_interpreter.Element(values, index).Value);
    }
}
