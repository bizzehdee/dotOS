using System;

namespace DotOS.DeviceSubsystem
{
    /// <summary>In which order drivers are suspended (#109): one that uses another's devices before it. They resume the other way round.</summary>
    internal static class SleepOrder
    {
        /// <param name="isBelow">Whether the first has a device below one of the second's.</param>
        /// <returns>The numbers from 0 to <paramref name="count"/>, each once. Where two are below each other, either comes first.</returns>
        public static int[] ChildrenFirst(int count, Func<int, int, bool> isBelow)
        {
            var order = new int[count];
            var isTaken = new bool[count];
            for (var place = 0; place < count; place++)
            {
                var next = -1;
                var fallback = -1;
                for (var one = 0; one < count && next < 0; one++)
                {
                    if (isTaken[one])
                        continue;
                    fallback = fallback < 0 ? one : fallback;
                    var isFree = true;
                    for (var other = 0; other < count && isFree; other++)
                        isFree = other == one || isTaken[other] || !isBelow(other, one);
                    if (isFree)
                        next = one;
                }

                order[place] = next < 0 ? fallback : next;
                isTaken[order[place]] = true;
            }

            return order;
        }
    }
}
