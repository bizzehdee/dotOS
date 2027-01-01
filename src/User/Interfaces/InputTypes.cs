namespace DotOS.Interfaces
{
    /// <summary>
    /// A key (#56, plan §9), as its USB HID usage id on the keyboard page (HID Usage Tables 1.5, section 10, page 0x07), so
    /// a USB keyboard's codes pass through and a PS/2 driver maps scan-code set 2 to these. Keymaps are written once,
    /// against these codes.
    /// </summary>
    public enum KeyCode : ushort
    {
        None = 0,
        A = 0x04, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
        D1 = 0x1E, D2, D3, D4, D5, D6, D7, D8, D9, D0,
        Enter = 0x28,
        Escape = 0x29,
        Backspace = 0x2A,
        Tab = 0x2B,
        Space = 0x2C,
        Minus = 0x2D,
        Equal = 0x2E,
        LeftBracket = 0x2F,
        RightBracket = 0x30,
        Backslash = 0x31,

        /// <summary>The key beside Enter on ISO keyboards: # and ~ on a UK one.</summary>
        NonUsHash = 0x32,
        Semicolon = 0x33,
        Apostrophe = 0x34,
        Grave = 0x35,
        Comma = 0x36,
        Period = 0x37,
        Slash = 0x38,
        CapsLock = 0x39,
        F1 = 0x3A, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
        Insert = 0x49,
        Home = 0x4A,
        PageUp = 0x4B,
        Delete = 0x4C,
        End = 0x4D,
        PageDown = 0x4E,
        Right = 0x4F,
        Left = 0x50,
        Down = 0x51,
        Up = 0x52,
        NumLock = 0x53,

        /// <summary>The key beside left Shift on ISO keyboards: \ and | on a UK one.</summary>
        NonUsBackslash = 0x64,
        LeftControl = 0xE0,
        LeftShift = 0xE1,
        LeftAlt = 0xE2,
        LeftGui = 0xE3,
        RightControl = 0xE4,
        RightShift = 0xE5,

        /// <summary>Right Alt, which is AltGr on international layouts.</summary>
        RightAlt = 0xE6,
        RightGui = 0xE7,
    }

    /// <summary>Which modifiers are held, and which locks are on, when an event happens.</summary>
    [System.Flags]
    public enum Modifiers : ushort
    {
        None = 0,
        Shift = 1 << 0,
        Control = 1 << 1,
        Alt = 1 << 2,
        AltGr = 1 << 3,
        Gui = 1 << 4,
        CapsLock = 1 << 5,
        NumLock = 1 << 6,
    }

    /// <summary>What an input event is (plan §9).</summary>
    public enum InputEventKind : byte
    {
        None = 0,
        KeyDown = 1,
        KeyUp = 2,

        /// <summary>A key held past the repeat delay, as typematic repeat makes it.</summary>
        KeyRepeat = 3,
        PointerMove = 4,
        PointerAbsolute = 5,
        Button = 6,
        Wheel = 7,
    }

    /// <summary>
    /// Roles on a subsystem's endpoint (#56), as badge bits Init sets on the capabilities it hands out: a source feeds the
    /// subsystem (an input driver, a clock), a subscriber reads from it, an admin changes its settings.
    /// </summary>
    public static class ServiceRoles
    {
        public const ulong Source = 1UL << 40;
        public const ulong Subscriber = 1UL << 41;
        public const ulong Admin = 1UL << 42;

        /// <summary>Console (#60): ask the owner a question through the trusted prompt.</summary>
        public const ulong Prompt = 1UL << 43;

        /// <summary>
        /// Device (#65): the ACPI subsystem, which reports the firmware's devices and describes their resources, and may do nothing
        /// else. Device carves and checks each one. FileSystem (#166): the directory <c>/EFI</c>, which the firmware starts the machine from, and nothing
        /// outside it: Package's.
        /// </summary>
        public const ulong Firmware = 1UL << 44;

        /// <summary>
        /// Device (#70): sessions to block devices, which reach every byte of a disk whatever the filesystem on it allows. Nobody
        /// else gets one, an admin included.
        /// </summary>
        public const ulong Storage = 1UL << 45;

        /// <summary>
        /// Device (#75): the FileSystem subsystem, which reports volumes for filesystem drivers to take, and nothing else, and is the only
        /// one to get sessions to those drivers, which reach every file of a volume.
        /// </summary>
        public const ulong FileSystem = 1UL << 46;

        /// <summary>
        /// FileSystem (#74): the directory <c>/Data</c>, as an admin's is <c>/</c>, and nothing outside it: for ApiNative, which gives each app
        /// its own directory there.
        /// </summary>
        public const ulong AppData = 1UL << 47;

        /// <summary>FileSystem (#78): the directory <c>/System/Logs</c> and nothing outside it: Log's.</summary>
        public const ulong LogFiles = 1UL << 48;

        /// <summary>FileSystem (#78): the directory <c>/System/Config</c> and nothing outside it: Config's.</summary>
        public const ulong ConfigFiles = 1UL << 49;

        /// <summary>FileSystem (#78): the directory <c>/Apps</c> and nothing outside it: Package's.</summary>
        public const ulong AppFiles = 1UL << 50;

        /// <summary>FileSystem (#78): <c>/</c> as an admin has it, but only to read; with a role for one directory, only that.</summary>
        public const ulong FileReader = 1UL << 51;

        /// <summary>
        /// FileSystem (#80): the directory <c>/System/Drivers</c> and nothing outside it: Package's, and with <see cref="FileReader"/> only to read:
        /// Device's.
        /// </summary>
        public const ulong DriverFiles = 1UL << 52;

        /// <summary>Device (#80): Package, which brings drivers that somebody installs, and may do nothing else there.</summary>
        public const ulong DriverInstaller = 1UL << 53;

        /// <summary>
        /// FileSystem (#174): <c>/</c> as an admin has it, but <c>/System</c>, <c>/Apps</c> and <c>/EFI</c> with all that is in them only to read: the shell's.
        /// </summary>
        public const ulong FileEditor = 1UL << 54;

        /// <summary>Network (#90): ApiNative, which has it make the sessions of apps, and may do nothing else there.</summary>
        public const ulong AppNetwork = 1UL << 56;

        /// <summary>
        /// Device (#86): the Network subsystem, the only one to get sessions to network cards, which see and send every frame whatever the
        /// firewall allows. Network (#88): whoever may reach the network through it.
        /// </summary>
        public const ulong Network = 1UL << 55;

        /// <summary>
        /// The Display subsystem's (#94). Device: the only one to get sessions to displays. Input: while it reads its events, nobody else gets any. Console: it passes on
        /// what is typed, and shows the text.
        /// </summary>
        public const ulong Display = 1UL << 57;

        /// <summary>Display (#95): ApiNative, which has it make the sessions of apps, and may do nothing else there.</summary>
        public const ulong AppDisplay = 1UL << 58;

        /// <summary>The desktop (#97), whom Display tells which windows there are, and Package which apps.</summary>
        public const ulong Desktop = 1UL << 59;

        /// <summary>FileSystem (#98): the directory <c>/Data/fetch</c> and nothing outside it, where <c>fetch</c> leaves what it got: Software's.</summary>
        public const ulong FetchedFiles = 1UL << 60;

        /// <summary>
        /// FileSystem (#186): <c>/</c> without <c>/System</c>, <c>/Apps</c>, <c>/Data</c> and <c>/EFI</c>, which are not there for it, whatever they are called: Picker's. What is opened
        /// with it goes to apps.
        /// </summary>
        public const ulong PickedFiles = 1UL << 61;

        /// <summary>FileSystem (#227): the directory <c>/Shared</c> and nothing outside it: ApiNative's, for the apps that may use what apps share.</summary>
        public const ulong SharedFiles = 1UL << 62;

        public static bool Has(ulong badge, ulong role) => (badge & role) != 0;
    }
}
