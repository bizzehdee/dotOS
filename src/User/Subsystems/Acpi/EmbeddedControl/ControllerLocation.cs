#nullable enable
using DotKernel.AcpiSubsystem.Aml;

namespace DotKernel.AcpiSubsystem.EmbeddedControl
{
    /// <summary>Where a controller's registers are (#64), and its device; null when only the ECDT describes it.</summary>
    internal sealed class ControllerLocation
    {
        public ControllerLocation(AmlNode? node, AmlSpace dataSpace, ulong data, AmlSpace controlSpace, ulong control, int? number = null, bool needsLock = false)
        {
            Node = node;
            DataSpace = dataSpace;
            Data = data;
            ControlSpace = controlSpace;
            Control = control;
            Event = number;
            NeedsLock = needsLock;
        }

        public AmlNode? Node { get; }

        public AmlSpace DataSpace { get; }

        public ulong Data { get; }

        public AmlSpace ControlSpace { get; }

        /// <summary>The command and status register.</summary>
        public ulong Control { get; }

        /// <summary>The general-purpose event it raises when it has events (#66); null when the firmware names none.</summary>
        public int? Event { get; }

        /// <summary>Whether the firmware uses it too, so that each command needs the global lock (#66).</summary>
        public bool NeedsLock { get; }
    }
}
