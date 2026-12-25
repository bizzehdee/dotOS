#nullable enable
using DotKernel.Interfaces;

namespace DotKernel.FileSystemSubsystem
{
    /// <summary>One open file or directory (#75), and whose it is.</summary>
    internal sealed class Session
    {
        public Session(ulong badge, ulong holder, Session? parent, FileRights rights)
        {
            Badge = badge;
            Holder = holder;
            Parent = parent;
            Rights = rights;
        }

        /// <summary>The badge of its capability.</summary>
        public ulong Badge { get; }

        /// <summary>The badge that was given out from outside, through which it was opened in the end; it counts against that one's limit.</summary>
        public ulong Holder { get; }

        /// <summary>The session it was opened through; null for the holder's own.</summary>
        public Session? Parent { get; }

        public FileRights Rights { get; }

        /// <summary>Where it was when it was opened, for the mounts below it.</summary>
        public string[] Path { get; private set; } = new string[0];

        /// <summary>The volume it is on; null for a directory of the <see cref="MountTable"/>'s own.</summary>
        public MountedVolume? Volume { get; private set; }

        /// <summary>On that volume; held until the session is closed and nobody uses it.</summary>
        public ulong Node { get; private set; }

        public bool IsDirectory { get; private set; } = true;

        /// <summary>Calls that are using it, and whether it was closed: the <see cref="SessionTable"/>'s, under its lock.</summary>
        public int Users { get; set; }

        public bool IsClosed { get; set; }

        /// <summary>Before anybody can have its capability.</summary>
        public void Set(string[] path, MountedVolume? volume, ulong node, bool isDirectory)
        {
            Path = path;
            Volume = volume;
            Node = node;
            IsDirectory = isDirectory;
        }
    }
}
