#nullable enable
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// A question of the trusted prompt on the desktop (#98). For the first second it takes no answer: whoever was typing or clicking when it came has not read it.
    /// </summary>
    internal sealed class PromptCover : Cover
    {
        private const int RestTicks = 4;

        private readonly string _question;
        private readonly bool _canBeOnce;
        private int _ticks;

        public PromptCover(int width, int height, ulong number, string question, bool canBeOnce) : base(width, height)
        {
            Number = number;
            _question = question;
            _canBeOnce = canBeOnce;
            Show(0);
        }

        public ulong Number { get; }

        public bool IsAnswered { get; private set; }

        public PromptAnswer Answer { get; private set; }

        // The last of the buttons.
        private int Yes => _canBeOnce ? 2 : 1;

        private bool IsResting => _ticks < RestTicks;

        public override void Key(KeyCode code, char character, bool isFirst)
        {
            if (IsResting || IsAnswered)
                return;
            if (character is 'y' or 'n')
                Show(character == 'y' ? Yes : 0);
            else if (character == 'o' && _canBeOnce)
                Show(1);
            else if (code == KeyCode.Escape)
                Push(0);
            else
                base.Key(code, character, isFirst);
        }

        public override void Tick()
        {
            if (!IsResting)
                return;
            _ticks++;
            if (!IsResting)
                Show(0);
        }

        protected override void Push(int button)
        {
            if (IsResting || IsAnswered)
                return;
            IsAnswered = true;
            Answer = button == 0 ? PromptAnswer.No : button == Yes ? PromptAnswer.Yes : PromptAnswer.OnlyThisTime;
        }

        private void Show(int chosen) => Show("[ dotOS trusted prompt ]",
            new[] { _question, "Only dotOS itself can cover the whole screen. No answer within two minutes is a no." }, _canBeOnce ? new[] { "Don't allow", "Only this time", "Allow" } : new[] { "Don't allow", "Allow" }, chosen, IsResting);
    }
}
