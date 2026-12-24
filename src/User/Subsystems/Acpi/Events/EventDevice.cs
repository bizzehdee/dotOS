#nullable enable
using System.Collections.Generic;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.Devices;

namespace DotKernel.AcpiSubsystem.Events
{
    /// <summary>
    /// A Generic Event Device (#69; ACPI 6.x, "Interrupt-signaled ACPI events"), which machines without the ACPI interrupt have instead: the
    /// method that each of its interrupts calls for. Its driver holds the interrupts and says only which of them came.
    /// </summary>
    internal sealed class EventDevice
    {
        public const string Id = "ACPI0013";

        private const string AnyLine = "_EVT";
        private const string HexDigits = "0123456789ABCDEF";

        private readonly AmlNode?[] _methods;
        private readonly uint[] _lines;

        private EventDevice(AmlNode?[] methods, uint[] lines)
        {
            _methods = methods;
            _lines = lines;
        }

        /// <summary>Null when no interrupt has a method.</summary>
        /// <param name="interrupts">As the device's <c>_CRS</c> gives them, since the methods are named after those numbers.</param>
        public static EventDevice? Read(AmlNode node, List<Interrupt> interrupts)
        {
            var methods = new AmlNode?[interrupts.Count];
            var lines = new uint[interrupts.Count];
            var hasMethod = false;
            for (var i = 0; i < methods.Length; i++)
            {
                var interrupt = interrupts[i];
                lines[i] = interrupt.Line;
                var own = interrupt.Line > byte.MaxValue ? null
                    : node.Find((interrupt.IsLevel ? "_L" : "_E") + HexDigits[(int)(interrupt.Line >> 4)].ToString() + HexDigits[(int)(interrupt.Line & 0xF)].ToString());
                methods[i] = own ?? node.Find(AnyLine);
                hasMethod |= methods[i] != null;
            }

            return hasMethod ? new EventDevice(methods, lines) : null;
        }

        /// <summary>Runs the method of the interrupt; false when it has none.</summary>
        public bool TryRun(AmlInterpreter interpreter, int index, out AmlResult result)
        {
            var method = index < _methods.Length ? _methods[index] : null;
            if (method == null)
            {
                result = default;
                return false;
            }

            // _EVT serves every line and is told which; a line's own method takes nothing.
            result = method.Object is AmlMethod { Arguments: 0 } ? interpreter.Evaluate(method) : interpreter.Evaluate(method, new AmlInteger(_lines[index]));
            return true;
        }
    }
}
