#nullable enable
using System.Collections.Generic;
using DotKernel.User.Runtime;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>
    /// Where volumes are in the one tree of names (#75). Those directories that only lead to them, <c>/</c> without a volume of its own and
    /// <c>/Volumes</c>, exist here alone, and hide whatever a volume has at the same place.
    /// </summary>
    internal sealed class MountTable
    {
        /// <summary>The directory that every volume appears in.</summary>
        public const string VolumesDirectory = "Volumes";

        // The number of /Volumes among /'s entries; a volume's own is a time.
        private const ulong VolumesNumber = 1;

        private readonly List<MountedVolume> _volumes = new List<MountedVolume>();
        private Lock _lock = new Lock();

        /// <summary>False when something is mounted there already, or it is neither <c>/</c>, in it, nor in <c>/Volumes</c>.</summary>
        public bool Add(MountedVolume volume)
        {
            var path = volume.Path;
            var isPlace = path.Length < 2 ? path.Length == 0 || !FilePath.AreAlike(path[0], VolumesDirectory)
                : path.Length == 2 && path[0] == VolumesDirectory;
            if (!isPlace)
                return false;
            _lock.Enter();
            var isFree = true;
            foreach (var other in _volumes)
                isFree &= other.Path.Length != path.Length || !StartsWith(path, other.Path);
            if (isFree)
                _volumes.Add(volume);
            _lock.Exit();
            return isFree;
        }

        public void Remove(MountedVolume volume)
        {
            _lock.Enter();
            _volumes.Remove(volume);
            _lock.Exit();
        }

        public MountedVolume[] All()
        {
            _lock.Enter();
            var volumes = _volumes.ToArray();
            _lock.Exit();
            return volumes;
        }

        /// <summary>The volume that <paramref name="path"/> is on, which is the one mounted deepest; null when it is on none.</summary>
        public MountedVolume? Find(string[] path)
        {
            if (IsVirtual(path))
                return null;
            MountedVolume? found = null;
            foreach (var volume in All())
            {
                if (StartsWith(path, volume.Path) && (found == null || volume.Path.Length > found.Path.Length))
                    found = volume;
            }

            // What is not mounted in /Volumes is not to be looked for on the volume at /.
            return found != null && found.Path.Length < 2 && path.Length > 0 && FilePath.AreAlike(path[0], VolumesDirectory) ? null : found;
        }

        /// <summary>Whether <paramref name="path"/> is a directory that exists only here.</summary>
        public bool IsVirtual(string[] path)
        {
            if (path.Length == 1)
                return FilePath.AreAlike(path[0], VolumesDirectory);
            if (path.Length != 0)
                return false;
            foreach (var volume in All())
            {
                if (volume.Path.Length == 0)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// What is mounted directly in the directory, or leads to that, after number <paramref name="after"/> (0 to begin): its name and
        /// number; false past the last.
        /// </summary>
        public bool NextIn(string[] directory, ulong after, out ulong number, out string name)
        {
            number = 0;
            name = string.Empty;
            if (directory.Length == 0 && after < VolumesNumber)
            {
                number = VolumesNumber;
                name = VolumesDirectory;
                return true;
            }

            foreach (var volume in All())
            {
                if (volume.Path.Length != directory.Length + 1 || !StartsWith(volume.Path, directory) || volume.Number <= after || (number != 0 && volume.Number > number))
                    continue;
                number = volume.Number;
                name = volume.Path[directory.Length];
            }

            return number != 0;
        }

        /// <summary>Whether something here hides the entry <paramref name="name"/> of a volume's <paramref name="directory"/>.</summary>
        public bool Hides(string[] directory, string name)
        {
            for (ulong last = 0; NextIn(directory, last, out last, out var own);)
            {
                if (FilePath.AreAlike(own, name))
                    return true;
            }

            return false;
        }

        private static bool StartsWith(string[] path, string[] start)
        {
            if (path.Length < start.Length)
                return false;
            for (var i = 0; i < start.Length; i++)
            {
                if (!FilePath.AreAlike(path[i], start[i]))
                    return false;
            }

            return true;
        }
    }
}
