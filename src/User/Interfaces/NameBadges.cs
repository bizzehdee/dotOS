namespace DotKernel.Interfaces
{
    /// <summary>
    /// How badges on Name's endpoint are divided (#49). Init gives the components it starts small badges, below
    /// <see cref="FirstMinted"/>. A badge with <see cref="Delegator"/> set may ask Name for new identities
    /// (<c>INameService.NewIdentity</c>), which Name mints from <see cref="FirstMinted"/> upwards and never with the
    /// delegator bit. Only Name and Init hold Name's endpoint unbadged, so no one else can choose a badge.
    /// </summary>
    public static class NameBadges
    {
        /// <summary>The bit that lets a caller mint identities: Init sets it on ApiNative's.</summary>
        public const ulong Delegator = 1UL << 62;

        /// <summary>The first badge Name mints; Init's own badges stay below it.</summary>
        public const ulong FirstMinted = 1UL << 32;

        public static bool IsDelegator(ulong badge) => (badge & Delegator) != 0;
    }
}
