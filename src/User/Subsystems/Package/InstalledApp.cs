#nullable enable
using DotKernel.Subsystems;

namespace DotKernel.PackageSubsystem
{
    /// <summary>One version of an app on disk: the number of its directory, and its package's header.</summary>
    internal sealed class InstalledVersion
    {
        public InstalledVersion(int number, PackageHeader header)
        {
            Number = number;
            Header = header;
        }

        public int Number { get; }

        public PackageHeader Header { get; }
    }

    /// <summary>An installed app (#78): which version is current, and which one was before it.</summary>
    internal sealed class InstalledApp
    {
        private const string CurrentStart = "current ";
        private const string PreviousStart = "previous ";
        private const int MaxDigits = 6;

        public InstalledApp(string name)
        {
            Name = name;
            Choice = new TwoCopies("choice");
        }

        public string Name { get; }

        /// <summary>The numbers of both on disk, which change in one step.</summary>
        public TwoCopies Choice { get; }

        public InstalledVersion? Current { get; set; }

        public InstalledVersion? Previous { get; set; }

        public static byte[] Write(InstalledVersion? current, InstalledVersion? previous) =>
            new ByteText().Add(CurrentStart + (current?.Number ?? 0).ToString()).EndLine().Add(PreviousStart + (previous?.Number ?? 0).ToString()).EndLine().ToArray();

        /// <summary>0 for none; false when it is not what <see cref="Write"/> writes.</summary>
        public static bool TryRead(byte[] text, out int current, out int previous)
        {
            current = previous = 0;
            var lines = ByteText.Read(text).Split('\n');
            if (lines.Length != 3 || !lines[0].StartsWith(CurrentStart) || !lines[1].StartsWith(PreviousStart)
                || !Decimal.TryParse(lines[0].Substring(CurrentStart.Length), MaxDigits, out var first)
                || !Decimal.TryParse(lines[1].Substring(PreviousStart.Length), MaxDigits, out var second))
                return false;
            current = (int)first;
            previous = (int)second;
            return true;
        }
    }
}
