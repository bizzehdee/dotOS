using DotKernel.Abi;

namespace DotKernel.Drivers
{
    /// <summary>Opening a real device from its <see cref="DeviceContext"/>. Not compiled into host tests.</summary>
    public sealed partial class VirtioPciDevice
    {
        /// <summary>
        /// The device <paramref name="context"/> gives, whose configuration space and BARs this takes.
        /// </summary>
        public static Status Open(DeviceContext context, out VirtioPciDevice device)
        {
            device = null;
            var status = context.Configuration(out var config);
            if (status != Status.Ok)
                return status;
            return Open(config, bar => context.MapBar(config, bar, out var block) == Status.Ok ? block : null, out device);
        }
    }
}
