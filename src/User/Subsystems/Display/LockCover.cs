#nullable enable
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>The picture of the <see cref="ScreenLock"/> (#98), and what is typed at it.</summary>
    internal sealed class LockCover : Cover
    {
        private const int Go = 1;

        private readonly ScreenLock _lock;
        private string _shown = string.Empty;

        public LockCover(int width, int height, ScreenLock screenLock) : base(width, height)
        {
            _lock = screenLock;
            Update();
        }

        public override void Key(KeyCode code, char character, bool isFirst)
        {
            if (code == KeyCode.Backspace)
                _lock.Erase();
            else if (code == KeyCode.Escape)
                _lock.Cancel();
            else if (code == KeyCode.Enter && isFirst)
                _lock.Enter();
            else if (code is not (KeyCode.Enter or KeyCode.Tab) && character != '\0')
                _lock.Type(character);
        }

        /// <summary>After anything that may have changed the lock.</summary>
        public void Update()
        {
            var step = _lock.Step;
            var says = step switch
            {
                LockStep.Unlock => "Type your PIN or password, then Enter.",
                LockStep.Old => "Type the PIN or password that is set now, then Enter.",
                LockStep.New when _lock.HasLock => "Type a new PIN or password, then Enter. Enter alone removes the lock.",
                LockStep.New => "Choose a PIN or password for this screen, then Enter.",
                LockStep.Again => "Type it once more, then Enter.",
                _ => "Reading the settings.",
            };
            var problem = _lock.IsBusy ? "One moment." : _lock.WaitSeconds != 0 ? "That was wrong too often. Wait " + Time(_lock.WaitSeconds) + "." : _lock.Problem;
            var field = step == LockStep.Starting ? string.Empty : new string('*', _lock.Length) + "_";
            var shown = says + "\n" + field + "\n" + problem;
            if (shown == _shown)
                return;
            _shown = shown;
            Show(step is LockStep.Unlock or LockStep.Starting ? "[ dotOS ]" : "[ dotOS screen lock ]", new[] { says, field, problem },
                step == LockStep.Starting ? new string[0] : step == LockStep.Unlock ? new[] { "Clear", "Unlock" } : new[] { "Cancel", "Continue" }, Go, false);
        }

        protected override void Push(int button)
        {
            if (button == Go)
                _lock.Enter();
            else
                _lock.Cancel();
        }

        private static string Time(int seconds) => seconds >= 120 ? ((seconds + 59) / 60).ToString() + " minutes" : seconds.ToString() + " seconds";
    }
}
