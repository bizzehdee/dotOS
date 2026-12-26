#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Fs.RamFs
{
    /// <summary>The driver of the initrd (#76), and of any other volume that is a ustar archive.</summary>
    [Driver("ram-fs", Version = "0.1.0", Kind = DriverKind.FileSystem, Instances = DriverInstances.PerDevice)]
    [Provides(typeof(IFileSystemDriver))]
    [MatchFileSystem("ustar")]
    [BootStart]
    internal static class Program
    {
        private static int Main() => DriverHost.Run(new VolumeDriver(Open));

        private static IServedVolume? Open(VolumeBytes volume, out Status status) => ArchiveVolume.Open(volume, out status);
    }
}
