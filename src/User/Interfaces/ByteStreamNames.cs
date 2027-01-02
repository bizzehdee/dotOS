namespace DotOS.Interfaces
{
    /// <summary>The names of the lines that the system uses itself (#196). <c>build/run.sh</c> gives a virtual machine's ports the same.</summary>
    public static class ByteStreamNames
    {
        /// <summary>What <c>dk deploy</c> sends packages on.</summary>
        public const string Deploy = "dotos.deploy";

        /// <summary>What GDB talks to the Debug subsystem on.</summary>
        public const string Debug = "dotos.debug";
    }
}
