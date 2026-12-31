#nullable enable
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DisplaySubsystem
{
    /// <summary>
    /// What is on the screen (#94), for all of Display's threads: the <see cref="DisplaySubsystem.Desktop"/> with its lock. One thread draws what the others change, so that
    /// many changes are drawn once.
    /// </summary>
    internal sealed class Scene
    {
        private const ulong FrameMilliseconds = 16;

        private readonly Notification _changed;
        private Lock _lock;
        private Framebuffer? _screen;
        private Desktop? _desktop;
        private TextScreen? _text;

        /// <summary>For this thread alone between <see cref="Enter"/> and <see cref="Leave"/>, also when there is no screen: a new one does not open it.</summary>
        public ScreenLock Lock { get; } = new ScreenLock();

        public Scene(Notification changed) => _changed = changed;

        /// <summary>Goes up when the text was lost, so that Console has to be asked for it again; 0 while there is no screen.</summary>
        public ulong TextGeneration { get; private set; }

        public bool HasScreen
        {
            get
            {
                _lock.Enter();
                var has = _screen != null && !_screen.IsGone;
                _lock.Exit();
                return has;
            }
        }

        /// <summary>The desktop, for this thread alone until <see cref="Leave"/>; null while there is no screen.</summary>
        public Desktop? Enter()
        {
            _lock.Enter();
            return _desktop;
        }

        public void Leave()
        {
            _lock.Exit();
            _changed.Signal(1);
        }

        public bool TryGetSize(out uint width, out uint height)
        {
            _lock.Enter();
            var screen = _screen;
            width = (uint)(screen?.Width ?? 0);
            height = (uint)(screen?.Height ?? 0);
            _lock.Exit();
            return screen != null;
        }

        /// <summary>Everything is shown there from now on. On one of another size it begins anew: apps are told that Display was, and ask again.</summary>
        public void Show(Framebuffer screen)
        {
            _lock.Enter();
            var old = _screen;
            _screen = screen;
            if (_desktop != null && old != null && old.Width == screen.Width && old.Height == screen.Height)
            {
                _desktop.Use(screen);
            }
            else
            {
                _desktop?.EndAll();
                _text = new TextScreen(screen.Width, screen.Height);
                _desktop = new Desktop(screen, _text, Lock);
                TextGeneration++;
            }

            _lock.Exit();
            old?.Close();
            _changed.Signal(1);
        }

        public void Write(string text)
        {
            var desktop = Enter();
            if (_text != null && desktop != null)
            {
                _text.Write(text);
                desktop.ConsoleChanged(_text.TakeChanged());
            }

            Leave();
        }

        /// <summary>Locks the screen, if there is a PIN, and returns when that can be seen.</summary>
        public void Secure()
        {
            _lock.Enter();
            Lock.Secure();
            _desktop?.LockChanged();
            if (_screen != null && !_screen.IsGone)
                _desktop?.Draw();
            _lock.Exit();
        }

        /// <summary>Draws for ever.</summary>
        public void Draw()
        {
            while (true)
            {
                _changed.Wait(0, out _);
                var begun = Clock.MonotonicNanoseconds;
                _lock.Enter();
                if (_screen != null && !_screen.IsGone)
                    _desktop?.Draw();
                _lock.Exit();

                // The others wait while this draws, so on a slow machine they get as long as it took.
                var took = (Clock.MonotonicNanoseconds - begun) / 1_000_000;
                Thread.Sleep(took > FrameMilliseconds ? took : FrameMilliseconds);
            }
        }
    }
}
