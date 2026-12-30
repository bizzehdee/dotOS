namespace DotOS.Interfaces
{
    /// <summary>
    /// What Desktop signals to Init when the person opens a program of the system's (#99), one bit for each. Init starts it then, and it ends when its window is closed: what is
    /// not open takes no memory.
    /// </summary>
    public static class SystemPrograms
    {
        public const ulong Software = 1 << 0;
        public const ulong Files = 1 << 1;
        public const ulong Settings = 1 << 2;
    }
}
