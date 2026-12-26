#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.Drivers.Fs.Fat32
{
    /// <summary>The driver of FAT32 volumes (#76).</summary>
    [Driver("fat32", Version = "0.1.0", Kind = DriverKind.FileSystem, Instances = DriverInstances.PerDevice)]
    [Provides(typeof(IFileSystemDriver))]
    [MatchFileSystem("fat32")]
    [BootStart]
    internal static class Program
    {
        private static int Main() => DriverHost.Run(new VolumeDriver(Open));

        private static IServedVolume? Open(VolumeBytes volume, out Status status) => FatVolume.Open(volume, line => Debug.Print(line), out status);
    }
}
