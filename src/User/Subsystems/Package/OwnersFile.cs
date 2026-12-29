#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Subsystems;

namespace DotKernel.PackageSubsystem
{
    /// <summary>
    /// What the owner decided, in a directory of its own on the system volume (#93, #92): read once, when it is first asked for, and written as a whole
    /// (<see cref="TwoCopies"/>). While there is no volume there is nothing in it. For one thread at a time.
    /// </summary>
    internal sealed class OwnersFile
    {
        private readonly OpenedDirectory _files;
        private readonly string _directory;
        private readonly TwoCopies _copies;
        private bool _isLoaded;

        /// <param name="files"><c>/Apps</c>, where no app can have a name with a space.</param>
        public OwnersFile(OpenedDirectory files, string directory, string name)
        {
            _files = files;
            _directory = directory;
            _copies = new TwoCopies(name);
        }

        /// <summary>
        /// Makes what is in memory the same as on the disk, unless it is. <see cref="Status.DeviceError"/> when there is something that cannot be read; then what it says is
        /// not known.
        /// </summary>
        /// <param name="read">False when it is not what was written.</param>
        public Status Load(Action clear, Func<byte[], bool> read)
        {
            if (_isLoaded)
                return Status.Ok;
            clear();
            var status = _files.OpenDirectory(_directory, FileRights.Read, out var directory);
            if (status == Status.NotFound)
                return Status.Ok;
            if (status != Status.Ok)
                return status;
            status = _copies.Load(directory, out var content, out var isDamaged);
            directory.Close();
            if (status != Status.Ok)
                return status;
            if (isDamaged || (content != null && !read(content)))
            {
                clear();
                return Status.DeviceError;
            }

            _isLoaded = true;
            return Status.Ok;
        }

        /// <summary>After <see cref="Load"/>. When it fails, the disk says what counts, and the next <see cref="Load"/> reads it.</summary>
        public Status Save(byte[] content)
        {
            var status = _isLoaded ? Status.Ok : _files.MakeDirectory(_directory);
            if (status == Status.AlreadyExists)
                status = Status.Ok;
            OpenedDirectory? directory = null;
            if (status == Status.Ok)
                status = _files.OpenDirectory(_directory, FileRights.Read | FileRights.Write, out directory);
            if (status == Status.Ok && !_isLoaded)
            {
                // The volume may have come since, with something from before: that counts, and the caller has to try again.
                status = _copies.Load(directory!, out var before, out var isDamaged);
                if (status == Status.Ok && (before != null || isDamaged))
                    status = Status.WouldBlock;
            }

            if (status == Status.Ok)
                status = _copies.Save(directory!, content);
            directory?.Close();
            _isLoaded = status == Status.Ok;
            return status;
        }
    }
}
