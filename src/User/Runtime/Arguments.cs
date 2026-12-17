namespace DotKernel.User.Runtime
{
    /// <summary>The argument string the kernel passed (#30), readable without the heap M8 brings.</summary>
    internal static unsafe class Arguments
    {
        /// <summary>Whether the argument string is exactly <paramref name="expected"/> (ASCII).</summary>
        public static bool Are(string expected)
        {
            var info = Start.Info;
            if (info == null || info->ArgumentsLength != (ulong)expected.Length)
                return false;
            for (var i = 0; i < expected.Length; i++)
            {
                if (info->Arguments[i] != expected[i])
                    return false;
            }

            return true;
        }
    }
}
