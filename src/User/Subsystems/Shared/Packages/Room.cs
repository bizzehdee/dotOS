namespace DotOS.Subsystems
{
    /// <summary>What the person is told when the machine has too little left for another program (#215): memory, threads or capabilities.</summary>
    internal static class Room
    {
        public static string NoneFor(string name) => "there is no room to run " + name + ": close another app first";
    }
}
