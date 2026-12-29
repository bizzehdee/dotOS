namespace DotKernel.DisplaySubsystem
{
    /// <summary>
    /// What has to be drawn again (#94): a few areas that never overlap by much. Two become one when that costs less than drawing both, and when there are too many, so it
    /// always covers what was added, and takes no memory for more. Pure: tested on the host.
    /// </summary>
    internal sealed class Damage
    {
        public const int MaxAreas = 16;

        private readonly Area _bounds;
        private readonly Area[] _areas = new Area[MaxAreas];

        /// <param name="bounds">Nothing outside it counts.</param>
        public Damage(Area bounds) => _bounds = bounds;

        public int Count { get; private set; }

        public Area this[int index] => _areas[index];

        public void Add(Area area)
        {
            area = area.Intersect(_bounds);
            if (area.IsEmpty)
                return;
            // The one that grows may now touch others that it did not before.
            for (var i = 0; i < Count;)
            {
                var both = area.Union(_areas[i]);
                if (both.Pixels > area.Pixels + _areas[i].Pixels)
                {
                    i++;
                    continue;
                }

                area = both;
                RemoveAt(i);
                i = 0;
            }

            if (Count == MaxAreas)
            {
                var nearest = Nearest(area);
                area = area.Union(_areas[nearest]);
                RemoveAt(nearest);
                Add(area);
                return;
            }

            _areas[Count++] = area;
        }

        public void Clear() => Count = 0;

        private int Nearest(Area area)
        {
            var best = 0;
            var least = long.MaxValue;
            for (var i = 0; i < Count; i++)
            {
                var more = area.Union(_areas[i]).Pixels - _areas[i].Pixels;
                if (more >= least)
                    continue;
                least = more;
                best = i;
            }

            return best;
        }

        private void RemoveAt(int index) => _areas[index] = _areas[--Count];
    }
}
