#nullable enable
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.User.Runtime;

namespace DotOS.FileSystemSubsystem
{
    /// <summary>The directories that the system volume always has (#77, plan §14.1).</summary>
    internal static class SystemLayout
    {
        /// <summary>Where each app has its own directory (#74).</summary>
        public const string Data = "Data";

        /// <summary>What apps have in common (#227), as far as the owner lets them.</summary>
        public const string Shared = "Shared";

        private const string System = "System";
        private const string Logs = "Logs";
        private const string Config = "Config";
        private const string Apps = "Apps";
        private const string Drivers = "Drivers";
        private const string Boot = "EFI";                  // the firmware's name for it; only the image has it
        private const string Fetch = "fetch";                // the app's, which makes it itself (#98)

        // Each after the one that it is in.
        private static readonly string[][] s_directories =
        {
            new[] { System }, new[] { System, Logs }, new[] { System, Config }, new[] { System, Drivers }, new[] { Apps }, new[] { Data }, new[] { Shared }, new[] { "Home" },
        };

        /// <summary>What <see cref="ServiceRoles.FileEditor"/> cannot change (#174): only their subsystems do.</summary>
        public static readonly string[] Protected = { System, Apps, Boot };

        /// <summary>What is not there for <see cref="ServiceRoles.PickedFiles"/> (#186): the settings, the logs, what starts the system, and what belongs to one app.</summary>
        public static readonly string[] Hidden = { System, Apps, Data, Boot };

        /// <summary>The one that a badge from outside with a role for it is; null for a badge without such a role.</summary>
        public static string[]? DirectoryOf(ulong badge) =>
            ServiceRoles.Has(badge, ServiceRoles.AppData) ? new[] { Data }
            : ServiceRoles.Has(badge, ServiceRoles.SharedFiles) ? new[] { Shared }
            : ServiceRoles.Has(badge, ServiceRoles.AppFiles) ? new[] { Apps }
            : ServiceRoles.Has(badge, ServiceRoles.LogFiles) ? new[] { System, Logs }
            : ServiceRoles.Has(badge, ServiceRoles.ConfigFiles) ? new[] { System, Config }
            : ServiceRoles.Has(badge, ServiceRoles.DriverFiles) ? new[] { System, Drivers }
            : ServiceRoles.Has(badge, ServiceRoles.Firmware) ? new[] { Boot }
            : ServiceRoles.Has(badge, ServiceRoles.FetchedFiles) ? new[] { Data, Fetch }
            : null;

        /// <summary>
        /// Makes those that are missing and flushes them; before the volume is mounted, so nobody finds it without them. What is there stays
        /// as it is. The first failure, after trying all: <see cref="Status.WrongType"/> for a file in the place of one.
        /// </summary>
        public static Status Make(MountedVolume volume, ulong time)
        {
            var first = Status.Ok;
            var isChanged = false;
            foreach (var path in s_directories)
            {
                var status = MakeOne(volume, path, time, ref isChanged);
                if (status == Status.Ok)
                    continue;
                Debug.Print("the system volume has no directory " + string.Join("/", path) + ": " + ((ulong)status).ToString());
                first = first == Status.Ok ? status : first;
            }

            var flushed = isChanged ? volume.Driver.Flush() : Status.Ok;
            return first == Status.Ok ? flushed : first;
        }

        private static Status MakeOne(MountedVolume volume, string[] path, ulong time, ref bool isChanged)
        {
            var directory = IFileSystemDriver.RootNode;
            var status = Status.Ok;
            for (var i = 0; status == Status.Ok && i < path.Length; i++)
            {
                status = volume.Driver.Lookup(directory, path[i], out var node);
                // Only the last may be missing: those above it were made before.
                if (status == Status.NotFound && i == path.Length - 1)
                {
                    status = volume.IsReadOnly ? Status.MissingRights : volume.Driver.Create(directory, path[i], true, time, out node);
                    isChanged |= status == Status.Ok;
                }

                if (directory != IFileSystemDriver.RootNode)
                    volume.Release(directory);
                directory = IFileSystemDriver.RootNode;
                if (status != Status.Ok)
                    break;
                directory = node;
                status = volume.Driver.GetAttributes(node, out var isDirectory, out _, out _, out _);
                if (status == Status.Ok && !isDirectory)
                    status = Status.WrongType;
            }

            if (directory != IFileSystemDriver.RootNode)
                volume.Release(directory);
            return status;
        }
    }
}
