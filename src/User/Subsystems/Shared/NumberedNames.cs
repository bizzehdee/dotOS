#nullable enable
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Subsystems
{
    /// <summary>Names of six digits (#78, #80), for the versions of something: a higher one came later. Pure: tested on the host.</summary>
    internal static class NumberedNames
    {
        public const int Last = 999_999;

        private const int Digits = 6;

        public static string Of(int number)
        {
            var digits = number.ToString();
            while (digits.Length < Digits)
                digits = "0" + digits;
            return digits;
        }

        /// <summary>0 for a name that is not a number and then <paramref name="end"/>.</summary>
        public static int Read(string name, string end = "")
        {
            if (name.Length != Digits + end.Length || !name.EndsWith(end))
                return 0;
            var number = 0;
            for (var i = 0; i < Digits; i++)
            {
                if (name[i] < '0' || name[i] > '9')
                    return 0;
                number = number * 10 + (name[i] - '0');
            }

            return number;
        }

        /// <summary>What is in a directory.</summary>
        public static Status In(OpenedDirectory from, string path, out List<string> names)
        {
            names = new List<string>();
            var status = from.OpenDirectory(path, FileRights.Read, out var directory);
            if (status != Status.Ok)
                return status;
            ulong position = 0;
            while ((status = directory.Next(ref position, out var entry)) == Status.Ok)
                names.Add(entry.Name);
            directory.Close();
            return status == Status.NotFound ? Status.Ok : status;
        }
    }
}
