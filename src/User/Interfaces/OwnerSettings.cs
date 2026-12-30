namespace DotOS.Interfaces
{
    /// <summary>
    /// The settings of the system that the owner changes in Settings (#99). Config lets that program reach these and no others: a lock's hash or a key of the network is not
    /// among them.
    /// </summary>
    public static class OwnerSettings
    {
        public const string Input = "system.input";
        public const string Display = "system.display";

        /// <summary>In <see cref="Input"/>: <c>us</c> or <c>uk</c>.</summary>
        public const string Keymap = "keymap";

        /// <summary>In <see cref="Input"/>: how far the pointer goes, in percent.</summary>
        public const string PointerSpeed = "pointer-speed";

        /// <summary>In <see cref="Display"/>: how long nobody does anything before the screen locks; 0 for never.</summary>
        public const string LockMinutes = "lock-minutes";

        public static bool Has(string section, string key) => section == Input ? key is Keymap or PointerSpeed : section == Display && key == LockMinutes;
    }
}
