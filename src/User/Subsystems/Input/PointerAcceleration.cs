namespace DotKernel.InputSubsystem
{
    /// <summary>Relative pointer motion (#56): each axis doubled past <see cref="Threshold"/> units in one event.</summary>
    internal static class PointerAcceleration
    {
        public const int Threshold = 4;

        public static int Apply(int delta) => delta > Threshold || delta < -Threshold ? delta * 2 : delta;
    }
}
