namespace System.Globalization
{
    /// <summary>What a number may hold when parsed (#44). Only <see cref="AllowHexSpecifier"/> changes anything here: digits are hex.</summary>
    [Flags]
    public enum NumberStyles
    {
        None = 0,
        AllowLeadingWhite = 1,
        AllowTrailingWhite = 2,
        AllowLeadingSign = 4,
        Integer = AllowLeadingWhite | AllowTrailingWhite | AllowLeadingSign,
        AllowHexSpecifier = 0x200,
        HexNumber = AllowLeadingWhite | AllowTrailingWhite | AllowHexSpecifier,
    }
}
