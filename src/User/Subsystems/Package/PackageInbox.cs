#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.User.Runtime;

namespace DotKernel.PackageSubsystem
{
    /// <summary>
    /// A package that comes in parts (#78, <c>dk deploy</c>), in a file beside the apps until it is whole. One at a time: a new one takes the place of
    /// one that never got whole. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class PackageInbox
    {
        /// <summary>In <c>/Apps</c>, where no app can have this name (<c>FileNames.IsSafe</c>).</summary>
        public const string FileName = "incoming package";

        private readonly OpenedDirectory _apps;
        private readonly byte[] _buffer = new byte[64 * 1024];
        private OpenedFile? _file;
        private ulong _left;
        private int _buffered;

        public PackageInbox(OpenedDirectory apps) => _apps = apps;

        public Status Begin(ulong length)
        {
            Discard();
            if (length == 0 || length > IPackages.MaxDeployBytes)
                return Status.InvalidArgument;
            var status = _apps.OpenFile(FileName, FileRights.Read | FileRights.Write, FileCreation.Always, out var file);
            if (status != Status.Ok)
                return status;
            _file = file;
            _left = length;
            return Status.Ok;
        }

        /// <summary><see cref="Status.InvalidArgument"/> for more than was said; whatever fails ends it.</summary>
        public Status Add(ReadOnlySpan<byte> part)
        {
            var status = _file == null || (ulong)part.Length > _left ? Status.InvalidArgument : Status.Ok;
            while (status == Status.Ok && part.Length != 0)
            {
                var count = part.Length < _buffer.Length - _buffered ? part.Length : _buffer.Length - _buffered;
                part.Slice(0, count).CopyTo(_buffer.AsSpan(_buffered, count));
                part = part.Slice(count);
                _buffered += count;
                _left -= (ulong)count;
                if (_buffered != _buffer.Length && _left != 0)
                    continue;
                status = _file!.Write(_buffer.AsSpan(0, _buffered));
                _buffered = 0;
            }

            if (status != Status.Ok)
                Discard();
            return status;
        }

        /// <summary>The whole package, for <see cref="Discard"/> when it is done with; <see cref="Status.InvalidArgument"/> when some is missing.</summary>
        public Status End(out OpenedFile? package)
        {
            package = _left == 0 ? _file : null;
            if (package != null)
                return Status.Ok;
            Discard();
            return Status.InvalidArgument;
        }

        /// <summary>One that is left when the machine stops goes with the next (<see cref="Begin"/>), or when the store is opened.</summary>
        public void Discard()
        {
            _buffered = 0;
            _left = 0;
            if (_file == null)
                return;
            _file.Close();
            _file = null;
            _apps.Remove(FileName);
        }
    }
}
