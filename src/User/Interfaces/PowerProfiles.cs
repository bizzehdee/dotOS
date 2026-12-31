using DotOS.Abi;

namespace DotOS.Interfaces
{
    /// <summary>The names of the power profiles (#102), in the settings and at the shell.</summary>
    public static class PowerProfiles
    {
        public const int Count = 3;

        public static string NameOf(PowerProfile profile) => profile switch
        {
            PowerProfile.Performance => "performance",
            PowerProfile.Saver => "saver",
            _ => "balanced",
        };

        public static bool TryFind(string name, out PowerProfile profile)
        {
            for (var i = 0; i < Count; i++)
            {
                profile = (PowerProfile)i;
                if (NameOf(profile) == name)
                    return true;
            }

            profile = PowerProfile.Balanced;
            return false;
        }
    }
}
