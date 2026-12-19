namespace DotKernel.Interfaces
{
    /// <summary>
    /// What a service name may be (#48): 1 to <see cref="MaxLength"/> ASCII letters, digits, <c>.</c> and <c>-</c>, made of
    /// dot-separated parts that each start and end with a letter or digit, such as <c>dk.api.native</c>. Names compare
    /// ordinally, so case matters. Pure: compiled into the Name subsystem, its clients and tests/Host.
    /// </summary>
    public static class ServiceName
    {
        public const int MaxLength = 64;

        public static bool IsValid(string name)
        {
            if (name == null || name.Length == 0 || name.Length > MaxLength)
                return false;
            var partStart = 0;
            for (var i = 0; i <= name.Length; i++)
            {
                if (i < name.Length && name[i] != '.')
                {
                    if (!IsLetterOrDigit(name[i]) && name[i] != '-')
                        return false;
                    continue;
                }

                // A part ends at i: it must be non-empty and start and end with a letter or digit.
                if (i == partStart || !IsLetterOrDigit(name[partStart]) || !IsLetterOrDigit(name[i - 1]))
                    return false;
                partStart = i + 1;
            }

            return true;
        }

        private static bool IsLetterOrDigit(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
    }
}
