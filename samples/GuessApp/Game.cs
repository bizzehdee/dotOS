namespace DotOS.Samples.GuessApp
{
    /// <summary>The game, without where it is played.</summary>
    public sealed class Game
    {
        public const int Largest = 100;

        private readonly int _secret;
        private int _guesses;

        /// <param name="secret">From 1 to <see cref="Largest"/>.</param>
        public Game(int secret) => _secret = secret;

        public bool IsOver { get; private set; }

        /// <summary>What to say about a line that was typed.</summary>
        public string Answer(string line)
        {
            if (!int.TryParse(line.Trim(), out var guess) || guess < 1 || guess > Largest)
                return $"A number from 1 to {Largest}, please.";
            _guesses++;
            if (guess != _secret)
                return guess < _secret ? "Higher." : "Lower.";
            IsOver = true;
            return _guesses == 1 ? "Right, the first time!" : $"Right! That took you {_guesses} guesses.";
        }
    }
}
