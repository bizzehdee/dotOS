#nullable enable
namespace DotKernel.NetworkSubsystem
{
    /// <summary>
    /// How many errors may be sent in a second (RFC 1812 §4.3.2.8 asks for a limit). It differs each second, since a stranger who can count on a
    /// fixed one can find out from it which ports this machine uses.
    /// </summary>
    internal sealed class ErrorBudget
    {
        private const int Least = 50;
        private const int Spread = 50;

        private readonly StackState _state;
        private ulong _ends;
        private int _left;

        public ErrorBudget(StackState state) => _state = state;

        public bool TrySpend()
        {
            if (_state.Now >= _ends)
            {
                _ends = _state.Now + StackState.Second;
                _left = Least + (int)(_state.Random() % Spread);
            }

            if (_left == 0)
                return false;
            _left--;
            return true;
        }
    }
}
