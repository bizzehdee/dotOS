#nullable enable
namespace DotKernel.PackageSubsystem
{
    /// <summary>A package's version (#78): three numbers, <c>1.20.3</c>, compared from the left. Pure: tested on the host.</summary>
    internal readonly struct PackageVersion
    {
        private const int Parts = 3;
        private const int MaxDigits = 9;

        private readonly int _major;
        private readonly int _minor;
        private readonly int _patch;

        private PackageVersion(int major, int minor, int patch)
        {
            _major = major;
            _minor = minor;
            _patch = patch;
        }

        /// <summary>Only the one way to write it: digits alone, and no zero before them.</summary>
        public static bool TryParse(string text, out PackageVersion version)
        {
            version = default;
            var parts = text.Split('.');
            if (parts.Length != Parts)
                return false;
            var numbers = new int[Parts];
            for (var i = 0; i < Parts; i++)
            {
                if (!Decimal.TryParse(parts[i], MaxDigits, out var number))
                    return false;
                numbers[i] = (int)number;
            }

            version = new PackageVersion(numbers[0], numbers[1], numbers[2]);
            return true;
        }

        /// <summary>Below 0 when this one is older, 0 when they are the same, above 0 when it is newer.</summary>
        public int CompareTo(PackageVersion other) =>
            _major != other._major ? _major - other._major : _minor != other._minor ? _minor - other._minor : _patch - other._patch;

        public override string ToString() => _major.ToString() + "." + _minor.ToString() + "." + _patch.ToString();
    }

    /// <summary>Numbers in a package's text, each with only one way to write it.</summary>
    internal static class Decimal
    {
        public static bool TryParse(string text, int maxDigits, out ulong value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > maxDigits || (text.Length > 1 && text[0] == '0'))
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
                value = value * 10 + (ulong)(text[i] - '0');
            }

            return true;
        }
    }
}
