#nullable enable
using DotOS.Interfaces;

namespace DotOS.PermissionsSubsystem
{
    /// <summary>
    /// One decision as Config keeps it (#213): nothing, <c>no</c>, or <c>yes</c> with the day it was last used, in days since 1970 and 0 when unknown. After a colon follows
    /// what exactly it was about; a <c>no</c> without that is about all. Pure: tested on the host.
    /// </summary>
    internal readonly struct Decision
    {
        private const string No = "no";
        private const string Yes = "yes ";
        private const string About = ": ";
        private const int MaxDigits = 6;

        private Decision(PermissionState state, string what, uint day)
        {
            State = state;
            What = what;
            Day = day;
        }

        /// <summary>Never <see cref="PermissionState.AllowedOnce"/>, which is not kept.</summary>
        public PermissionState State { get; }

        public string What { get; }

        public uint Day { get; }

        public static Decision Refused(string what) => new Decision(PermissionState.Refused, what, 0);

        public static Decision Allowed(string what, uint day) => new Decision(PermissionState.Allowed, what, day);

        public static Decision Read(string stored)
        {
            if (stored.Length == 0)
                return default;
            var colon = stored.IndexOf(About);
            var what = colon < 0 ? string.Empty : stored.Substring(colon + About.Length);
            var head = colon < 0 ? stored : stored.Substring(0, colon);
            if (head == No)
                return Refused(what);
            // What nobody can have written is a no to everything.
            return head.StartsWith(Yes) && TryNumber(head.Substring(Yes.Length), out var day) ? Allowed(what, day) : Refused(string.Empty);
        }

        public string Write() => State == PermissionState.NotDecided ? string.Empty
            : (State == PermissionState.Allowed ? Yes + Day.ToString() : No) + (What.Length == 0 ? string.Empty : About + What);

        /// <summary>What it says about <paramref name="what"/>.</summary>
        public PermissionState For(string what) =>
            State == PermissionState.Refused && What.Length == 0 || (State != PermissionState.NotDecided && What == what) ? State : PermissionState.NotDecided;

        private static bool TryNumber(string text, out uint value)
        {
            value = 0;
            if (text.Length == 0 || text.Length > MaxDigits)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
                value = value * 10 + (uint)(text[i] - '0');
            }

            return true;
        }
    }
}
