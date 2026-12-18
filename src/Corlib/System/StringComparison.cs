namespace System
{
    /// <summary>How strings compare (#44). Culture is not supported, so the culture-aware members act as their ordinal ones.</summary>
    public enum StringComparison
    {
        CurrentCulture = 0,
        CurrentCultureIgnoreCase = 1,
        InvariantCulture = 2,
        InvariantCultureIgnoreCase = 3,
        Ordinal = 4,
        OrdinalIgnoreCase = 5,
    }
}
