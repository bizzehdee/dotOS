namespace DotOS.Abi
{
    /// <summary>Between speed and energy (#102): the second argument of <c>MachinePower(root, profile)</c>.</summary>
    public enum PowerProfile : byte
    {
        Balanced = 0,
        Performance = 1,
        Saver = 2,
    }
}
