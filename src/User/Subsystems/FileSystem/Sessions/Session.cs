#nullable enable
using DotOS.Interfaces;

namespace DotOS.FileSystemSubsystem
{
    /// <summary>One open file or directory (#75), and whose it is.</summary>
    internal sealed class Session
    {
        public Session(ulong badge, ulong root, ulong holder, Session? parent, FileRights rights)
        {
            Badge = badge;
            Root = root;
            Holder = holder;
            Parent = parent;
            Rights = rights;
        }

        /// <summary>The badge of its capability.</summary>
        public ulong Badge { get; }

        /// <summary>The badge that was given out from outside, through which it was opened in the end; its own for that one.</summary>
        public ulong Root { get; }

        /// <summary>Whose limit it counts against: the <see cref="Root"/>, or for an app's (#74) the directory that the app was given.</summary>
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

        /// <summary>What it is instead of a file or directory, when it is one of <see cref="IFileSystem.OpenNames"/>.</summary>
        public NamedPath[]? Names { get; set; }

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

    /// <summary>A path from the directory of the session's <see cref="Session.Root"/>, and what may be done with what is there.</summary>
    internal sealed class NamedPath
    {
        public NamedPath(string name, string path, FileRights rights)
        {
            Name = name;
            Path = path;
            Rights = rights;
        }

        public string Name { get; }

        public string Path { get; }

        public FileRights Rights { get; }
    }
}
