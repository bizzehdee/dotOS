namespace DotKernel.Processes
{
    /// <summary>
    /// The note naming the API subsystem an executable runs under (#49, plan §2): <c>.note.dotkernel.subsystem</c>, owned
    /// by <see cref="Owner"/>, of type <see cref="Type"/>, its descriptor the subsystem's name and a terminating zero.
    /// <c>src/User/Runtime/Common/SubsystemNote.S</c> writes it into every user image.
    /// </summary>
    public static class SubsystemNote
    {
        public const string Owner = "DotKernel";
        public const uint Type = 1;

        /// <summary>The native API subsystem's name: every image the tree builds today.</summary>
        public const string Native = "native";
    }
}
