namespace DotOS.Interfaces
{
    /// <summary>How much an event matters (#60).</summary>
    public enum LogLevel : byte
    {
        Debug = 0,
        Info = 1,
        Warning = 2,
        Error = 3,

        /// <summary>A security audit event, in the hash-chained stream.</summary>
        Audit = 4,

        /// <summary>A crash report a supervisor asked for.</summary>
        Crash = 5,
    }

    /// <summary>
    /// What a Log capability's badge may do (#60). A writer's badge is minted by Log: its low bits name the writer, and Init
    /// can add flags at minting. Readers and delegators are bits Init sets on its own copies.
    /// </summary>
    public static class LogBadges
    {
        /// <summary>Mint writers and Config sections under <c>system.</c>, with any flag: Init's alone.</summary>
        public const ulong SystemDelegator = 1UL << 50;

        /// <summary>Mint plain writers and Config sections under <c>app.</c>: ApiNative's.</summary>
        public const ulong AppDelegator = 1UL << 51;

        /// <summary>Mint plain writers and Config sections under <c>driver.</c>: Device's.</summary>
        public const ulong DriverDelegator = 1UL << 52;

        /// <summary>Ask for crash reports: a supervisor's.</summary>
        public const ulong Reporter = 1UL << 53;

        /// <summary>Write to the audit stream.</summary>
        public const ulong Auditor = 1UL << 54;

        /// <summary>Read every stream, and check the audit chain.</summary>
        public const ulong Reader = 1UL << 55;

        /// <summary>Mint Config sections for what the owner decided about apps (#213), which no app reaches: Permissions'.</summary>
        public const ulong PermissionDelegator = 1UL << 56;

        /// <summary>Read and change the settings of <see cref="OwnerSettings"/>, whosever they are, and no others: Settings' (#99).</summary>
        public const ulong OwnerSettings = 1UL << 57;

        /// <summary>The flags Init may add to a writer it mints.</summary>
        public const ulong Flags = AppDelegator | DriverDelegator | Reporter | Auditor | Reader;

        /// <summary>The writer's number, the bits Log assigns; 0 for a capability that is no writer.</summary>
        public const ulong WriterMask = (1UL << 40) - 1;

        public static bool Has(ulong badge, ulong flag) => (badge & flag) != 0;
    }
}
