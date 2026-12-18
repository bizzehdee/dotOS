namespace DotKernel.User.Runtime
{
    /// <summary>The exit codes the runtime itself ends a program with (#30). A program's own come from its <c>Main</c>.</summary>
    internal static class ExitCodes
    {
        /// <summary>The kernel's start information was not the version this runtime reads.</summary>
        public const ulong BadStartInfo = 254;

        /// <summary>A runtime helper could not carry on: a failed cast, <c>throw</c>, a fail-fast, running out of memory.</summary>
        public const ulong RuntimeFailure = 255;
    }
}
