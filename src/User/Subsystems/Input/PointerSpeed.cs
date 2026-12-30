namespace DotOS.InputSubsystem
{
    /// <summary>
    /// How far the pointer goes for what the mouse says (#99): <see cref="PointerAcceleration"/>, then the owner's percentage. What is less than a step is kept for the next
    /// time, so that a slow hand moves it too. Under Input's lock.
    /// </summary>
    internal sealed class PointerSpeed
    {
        public const int Least = 10;
        public const int Most = 1000;
        private const int Whole = 100;
        private const int MostUnits = 1 << 16;       // no mouse moves that far at once

        private int _percent = Whole;
        private int _restX;
        private int _restY;

        /// <summary>False for a percentage that would leave the person without a pointer.</summary>
        public bool Use(int percent)
        {
            if (percent is < Least or > Most)
                return false;
            _percent = percent;
            _restX = _restY = 0;
            return true;
        }

        public int X(int delta) => Scale(delta, ref _restX);

        public int Y(int delta) => Scale(delta, ref _restY);

        private int Scale(int delta, ref int rest)
        {
            delta = delta > MostUnits ? MostUnits : delta < -MostUnits ? -MostUnits : delta;
            // It turned round: what is kept points the other way.
            if ((delta > 0 && rest < 0) || (delta < 0 && rest > 0))
                rest = 0;
            var all = (PointerAcceleration.Apply(delta) * _percent) + rest;
            rest = all % Whole;
            return all / Whole;
        }
    }
}
