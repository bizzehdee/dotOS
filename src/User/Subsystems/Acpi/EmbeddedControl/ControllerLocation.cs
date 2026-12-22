#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>Where a controller's registers are (#64), and its device; null when only the ECDT describes it.</summary>
    internal sealed class ControllerLocation
    {
        public ControllerLocation(AmlNode? node, AmlSpace dataSpace, ulong data, AmlSpace controlSpace, ulong control)
        {
            Node = node;
            DataSpace = dataSpace;
            Data = data;
            ControlSpace = controlSpace;
            Control = control;
        }

        public AmlNode? Node { get; }

        public AmlSpace DataSpace { get; }

        public ulong Data { get; }

        public AmlSpace ControlSpace { get; }

        /// <summary>The command and status register.</summary>
        public ulong Control { get; }
    }
}
