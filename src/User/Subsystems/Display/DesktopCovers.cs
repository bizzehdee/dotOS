#nullable enable
using DotOS.Interfaces;

namespace DotOS.DisplaySubsystem
{
    /// <summary>What lies over all windows and takes all keys (#98): the trusted prompt, and above that the screen lock.</summary>
    internal sealed partial class Desktop
    {
        private readonly ScreenLock _lock;
        private bool _isCovered;                            // by either of them, or by the console with a prompt
        private Cover? _cover;                              // none while the console has the prompt
        private Surface? _coverSurface;
        private ulong _prompt;                              // 0 for none
        private string _question = string.Empty;
        private bool _canBeOnce;
        private bool _isTextPrompt;                         // it is on the console, as there is no desktop
        private ulong _answered;
        private ConsolePlace _consolePlace = ConsolePlace.Below;

        private enum ConsolePlace
        {
            None,
            Below,
            Above,
        }

        /// <summary>A trusted prompt is up from now on, or none with number 0. It is above all but the lock, and no window gets anything until it is gone.</summary>
        public void SetPrompting(ulong number, string question, bool canBeOnce = false)
        {
            if (_prompt == number)
                return;
            _prompt = number;
            _question = question;
            _canBeOnce = canBeOnce;
            _isTextPrompt = number != 0 && !_hasDesktop;
            // A key that was held must not become part of the answer.
            ForgetKeys();
            UpdateCover();
        }

        /// <summary>The answer that was given on the screen, once.</summary>
        public bool TakeAnswer(out ulong prompt, out PromptAnswer answer)
        {
            prompt = 0;
            answer = PromptAnswer.No;
            if (_cover is not PromptCover { IsAnswered: true } cover || cover.Number != _prompt || _answered == _prompt)
                return false;
            _answered = prompt = _prompt;
            answer = cover.Answer;
            return true;
        }

        /// <summary>Locks the screen, or asks for a PIN first.</summary>
        public void LockScreen()
        {
            _lock.Lock();
            UpdateCover();
        }

        /// <summary>Lets the person choose another PIN, or none.</summary>
        public void ChangeLock()
        {
            _lock.Change();
            UpdateCover();
        }

        /// <summary>Somebody else did something with the lock.</summary>
        public void LockChanged() => UpdateCover();

        private bool KeyForCover(InputEventKind kind, KeyCode code, char character)
        {
            if (_cover == null)
                return false;
            if (kind != InputEventKind.KeyUp)
                _cover.Key(code, character, kind == InputEventKind.KeyDown);
            _presses++;
            CoverUsed();
            return true;
        }

        private void CoverUsed()
        {
            if (_cover is LockCover)
                UpdateCover();
            else
                CoverChanged();
        }

        private void TickCover()
        {
            _lock.Tick();
            _cover?.Tick();
            UpdateCover();
        }

        private void CoverChanged()
        {
            if (_cover != null)
                _compositor.Changed(_coverSurface!, _cover.TakeChanged());
        }

        private void UpdateCover()
        {
            var next = _lock.IsCovering ? _cover as LockCover ?? new LockCover(_width, _height, _lock)
                : _prompt == 0 || _isTextPrompt ? null
                : _cover is PromptCover shown && shown.Number == _prompt ? _cover
                : (Cover)new PromptCover(_width, _height, _prompt, _question, _canBeOnce);
            (next as LockCover)?.Update();
            if (next != _cover)
            {
                if (_coverSurface != null)
                    _compositor.Remove(_coverSurface);
                _cover = next;
                _coverSurface = next == null ? null : new Surface(next, 0, 0, _width, _height, true);
                if (_coverSurface != null)
                    _compositor.Add(_coverSurface);
                ForgetKeys();
            }

            CoverChanged();
            var isCovered = next != null || _prompt != 0;
            if (isCovered != _isCovered)
            {
                EndSwitch();
                _pulled = null;
                _isGuiAlone = false;
                ForgetKeys();
                _isCovered = isCovered;
                if (isCovered)
                    _grabbed = null;
                if (_focus != null)
                    Tell(_focus, new WindowEvent { Kind = isCovered ? WindowEventKind.FocusLost : WindowEventKind.FocusGained });
                // Display begins covered, until it knows whether there is a lock, and windows come back meanwhile (#218). Not when somebody typed or clicked since.
                else if (!isCovered && _expected != null && _expected.App.OpenedAt == _presses)
                    SetFocus(_expected);
                _expected = isCovered ? _expected : null;
                MovedUnderPointer();
            }

            PlaceConsole();
        }

        // Above the windows with a prompt, below them without a desktop, and else not there.
        private void PlaceConsole()
        {
            var place = _isTextPrompt ? ConsolePlace.Above : _hasDesktop ? ConsolePlace.None : ConsolePlace.Below;
            if (place == _consolePlace)
                return;
            if (_consolePlace != ConsolePlace.None)
                _compositor.Remove(_console);
            _consolePlace = place;
            if (place != ConsolePlace.None)
                _compositor.Add(_console);
            if (place == ConsolePlace.Below)
                _compositor.Lower(_console);
            RaiseCover();
        }

        private void RaiseCover()
        {
            if (_isTextPrompt)
                _compositor.Raise(_console);
            if (_coverSurface != null)
                _compositor.Raise(_coverSurface);
        }
    }
}
