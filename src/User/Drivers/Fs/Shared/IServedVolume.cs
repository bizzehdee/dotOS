#nullable enable
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Drivers.Fs
{
    /// <summary>A volume's filesystem, as <see cref="VolumeServer"/> serves it (#76), one call at a time.</summary>
    internal interface IServedVolume : IFileSystemDriver
    {
        /// <summary>It has changes that <see cref="WriteBack"/> would write.</summary>
        bool HasChanges { get; }

        /// <summary>Hands every change on to the volume, without waiting for the medium.</summary>
        Status WriteBack();

        /// <summary>Nobody uses it any more: everything goes to the medium.</summary>
        Status Finish();
    }
}
