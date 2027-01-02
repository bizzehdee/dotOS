#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

namespace DotOS.Tests
{
    /// <summary>Static fields of generic classes that are set as the program runs (#262): code for reference types is shared, and its static constructors need the type with it.</summary>
    public static class GenericStaticsCheck
    {
        public const string Expected = "int 1; One 2; Two 3; string 4; list of One 5; int 1; One 2; Two 3; string 4; list of One 5; fails One; fails One; fails int; ";

        // Nothing that could be worked out before the program runs.
        private static int s_made;

        public static string Run()
        {
            s_made = 0;
            var log = new StringBuilder();
            for (var i = 0; i < 2; i++)
            {
                Tell<int>(log, "int");
                Tell<One>(log, "One");
                Tell<Two>(log, "Two");
                Tell<string>(log, "string");
                Tell<List<One>>(log, "list of One");
            }

            Fail<One>(log, "One");
            Fail<One>(log, "One");
            Fail<int>(log, "int");
            return log.ToString();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Tell<T>(StringBuilder log, string name) =>
            log.Append(name).Append(' ').Append(Kept<T>.Number).Append(Kept<T>.Items.Count == 0 ? "; " : " has items; ");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Fail<T>(StringBuilder log, string name)
        {
            try
            {
                log.Append(Broken<T>.Number);
            }
            catch (TypeInitializationException)
            {
                log.Append("fails ").Append(name).Append("; ");
            }
        }

        private static int Next() => ++s_made;

        private static class Kept<T>
        {
            public static readonly int Number = Next();
            public static readonly List<T> Items = new List<T>();
        }

        private static class Broken<T>
        {
            public static readonly int Number = Next() > 0 ? throw new InvalidOperationException() : 0;
        }

        private sealed class One
        {
        }

        private sealed class Two
        {
        }
    }
}
