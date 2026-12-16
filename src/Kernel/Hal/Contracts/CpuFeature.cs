namespace DotKernel.Hal.Contracts
{
    /// <summary>One CPU feature as the HAL reports it: a fixed name and its state.</summary>
    internal readonly struct CpuFeature
    {
        public CpuFeature(string name, FeatureState state)
        {
            Name = name;
            State = state;
        }

        public string Name { get; }

        public FeatureState State { get; }
    }
}
