using System;

namespace DotOS.Interfaces
{
    /// <summary>What an app can be allowed (#213). An app has only those that its signed manifest names, and of these what the owner has not taken away.</summary>
    [Flags]
    public enum AppPermissions : uint
    {
        None = 0,

        /// <summary>To read the clock.</summary>
        Time = 1 << 0,

        /// <summary>To write to the terminal and read from it.</summary>
        Console = 1 << 1,

        /// <summary>To show windows, and get what is typed into them.</summary>
        Gui = 1 << 2,

        /// <summary>The next three as the first three of <see cref="AppAccess"/>, in the same order. These and <see cref="Listen"/> are asked for (#223).</summary>
        NetworkMachine = 1 << 3,
        NetworkLocal = 1 << 4,
        NetworkInternet = 1 << 5,

        /// <summary>To let others connect to it, at the ports in its manifest.</summary>
        Listen = 1 << 6,

        /// <summary>To change what is in its own directory (#227). To read that needs no permission: every app can.</summary>
        DataWrite = 1 << 7,

        /// <summary>To read what is in the directory that apps share, and to change it; each without the other. These are asked for.</summary>
        SharedRead = 1 << 8,
        SharedWrite = 1 << 9,

        Network = NetworkMachine | NetworkLocal | NetworkInternet,

        Shared = SharedRead | SharedWrite,
    }

    /// <summary>What the owner said about an app and a permission (#213).</summary>
    public enum PermissionState : byte
    {
        /// <summary>Nothing: it has what is given on installation, and is asked about the rest.</summary>
        NotDecided = 0,

        Allowed = 1,

        /// <summary>As long as this run of the app.</summary>
        AllowedOnce = 2,

        Refused = 3,
    }

    /// <summary>The permissions as people see them (#213), in the order of their bits.</summary>
    public static class PermissionList
    {
        /// <summary>The place of the first reach of <see cref="AppAccess"/> among the bits.</summary>
        private const int NetworkShift = 3;

        /// <summary>Those that the owner is asked about when an app first needs them. The others are given on installation.</summary>
        public const AppPermissions Asked = AppPermissions.Network | AppPermissions.Listen | AppPermissions.Shared;

        private static readonly string[] s_names = { "time", "console", "gui", "network-machine", "network-local", "network-internet", "listen", "data-write", "data-shared-read", "data-shared-write" };

        private static readonly string[] s_texts =
        {
            "read the clock",
            "use the terminal",
            "show windows",
            "talk to other programs on this machine",
            "talk to the local network",
            "talk to the internet",
            "let others connect to it",
            "change its own files",
            "read the files that apps share",
            "change and delete the files that apps share",
        };

        /// <summary>What every app can do, whatever its manifest and the owner say (#227), and what it is.</summary>
        public const string Always = "data-read";

        public const string AlwaysText = "read its own files";

        public static int Count => s_names.Length;

        /// <summary>The permissions to talk to those.</summary>
        public static AppPermissions Of(AppAccess reaches) => (AppPermissions)((uint)reaches << NetworkShift) & AppPermissions.Network;

        /// <summary>With whom an app with these may talk.</summary>
        public static AppAccess Reaches(AppPermissions permissions) => (AppAccess)((uint)(permissions & AppPermissions.Network) >> NetworkShift);

        public static AppPermissions At(int index) => (AppPermissions)(1U << index);

        /// <summary>As the owner types it.</summary>
        public static string NameAt(int index) => s_names[index];

        /// <summary>What it lets an app do.</summary>
        public static string TextAt(int index) => s_texts[index];

        /// <summary>The place of the permission with that name, or of the one with that single bit; -1 when there is none.</summary>
        public static int IndexOf(string name)
        {
            for (var i = 0; i < s_names.Length; i++)
            {
                if (s_names[i] == name)
                    return i;
            }

            return -1;
        }

        public static int IndexOf(AppPermissions permission)
        {
            for (var i = 0; i < s_names.Length; i++)
            {
                if (At(i) == permission)
                    return i;
            }

            return -1;
        }
    }
}
