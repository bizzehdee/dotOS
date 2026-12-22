using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Drivers
{
    /// <summary>Opening a real device from its <see cref="DeviceContext"/>. Not compiled into host tests.</summary>
    public sealed partial class VirtioPciDevice
    {
        private const int MaxMemoryResources = 6;

        /// <summary>
        /// The device <paramref name="context"/> gives, whose configuration space and BARs this takes. Memory resources are
        /// numbered in BAR order, not by BAR, so a BAR is found by its address.
        /// </summary>
        public static Status Open(DeviceContext context, out VirtioPciDevice device)
        {
            device = null;
            var status = context.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            return Open(config, bar => MapBar(context, config, bar), out device);
        }

        private static RegisterBlock MapBar(DeviceContext context, PciConfig config, int bar)
        {
            if (!config.TryGetBar(bar, out var decoded) || decoded.IsIo)
                return null;
            for (var i = 0; i < MaxMemoryResources; i++)
            {
                if (context.TryDescribe(ResourceKind.Mmio, i, out var physical, out _) && physical == decoded.Address)
                    return context.MapRegisters(i, out var block) == Status.Ok ? block : null;
            }

            return null;
        }
    }
}
