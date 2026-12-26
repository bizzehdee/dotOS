namespace DotKernel.Hal.Contracts
{
    /// <summary>
    /// The compile-time completeness check (plan §3.1). Calling <see cref="Verify"/> with the
    /// architecture's aliases fails the build when an alias is missing (CS0246), names a class that does
    /// not implement its contract (CS0311), or that class lacks a member (CS0535).
    /// </summary>
    internal static class HalCheck
    {
        public static void Verify<TCpu, TTrap, TPlatform, TMmu, TIrq, TTimer, TContext, TSmp, TSyscall, TIommu>()
            where TCpu : IHalCpu
            where TTrap : IHalTrap
            where TPlatform : IHalPlatform
            where TMmu : IHalMmu
            where TIrq : IHalIrq
            where TTimer : IHalTimer
            where TContext : IHalContext
            where TSmp : IHalSmp
            where TSyscall : IHalSyscall
            where TIommu : IHalIommu
        {
        }
    }
}
