using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.DesktopSubsystem
{
    /// <summary>The windows of the desktop itself (#97), all for one thread, with one notification.</summary>
    internal sealed class Shell
    {
        /// <summary>How often the clock, and a Display that was started again, are looked at.</summary>
        public const ulong LookNanoseconds = 1_000_000_000;

        private const int BarHeight = 36;
        private const int LauncherWidth = 340;
        private const int LauncherHeight = 400;
        private const int MaxShown = 64;                    // as many as Display has

        private readonly IDisplay _display;
        private readonly Launching _launching;
        private readonly ITime _time;
        private readonly IPower _power;                     // null in the shell's own tests
        private readonly Theme _theme;
        private readonly Notification _changed;
        private readonly Notification _programs;           // Init's, who starts what is opened (SystemPrograms)
        private readonly TaskList _tasks = new TaskList();
        private readonly Label _clock = new Label("     ");
        private Window _background;
        private GuiWindow _bar;
        private GuiWindow _launcher;                        // null while it is closed
        private bool _closesLauncher;
        private ListBox _apps;
        private Label _message;
        private int _height;

        public Shell(IDisplay display, Launching launching, ITime time, IPower power, Theme theme, Notification changed, Notification programs)
        {
            _display = display;
            _launching = launching;
            _time = time;
            _power = power;
            _theme = theme;
            _changed = changed;
            _programs = programs;
        }

        public Status Open(int width, int height)
        {
            _height = height;
            var status = Window.Open("background", width, height, out _background, WindowKind.Background, _changed);
            if (status != Status.Ok)
                return status;
            Wallpaper.Paint(_background.Pixels, width, height);
            status = _background.Show();
            if (status == Status.Ok)
                status = GuiWindow.Open("bar", width, BarHeight, out _bar, _theme, WindowKind.Bar, _changed);
            if (status != Status.Ok)
                return status;
            _tasks.Chosen = Choose;
            var all = Stack.Across().Add(new Button("Apps", ToggleLauncher)).Add(_tasks, fills: true).Add(_clock);
            all.Padding = 4;
            _bar.Content = all;
            ShowTime();
            return Refresh();
        }

        /// <summary>Everything that happened. <see cref="Status.PeerDied"/> when Display does not know the desktop.</summary>
        public Status Update(ulong bits)
        {
            if ((bits & IDisplay.LauncherBit) != 0)
                ToggleLauncher();
            // Nothing is expected, but a Display that was started again is noticed here.
            while (_background.Next(out _) == Status.Ok)
            {
            }

            ShowTime();
            var status = _bar.Update();
            if (_launcher != null)
            {
                _launcher.Update();
                if (_closesLauncher || _launcher.IsClosed)
                    CloseLauncher();
            }

            var known = Refresh();
            // What the last lines changed.
            _bar.Update();
            return known != Status.Ok ? known : status;
        }

        private Status Refresh()
        {
            var tasks = new List<Task>();
            for (uint i = 0; i < MaxShown; i++)
            {
                var status = _display.WindowAt(i, out var window, out var app, out var title, out var states);
                if (status == Status.NotFound)
                    break;
                if (status != Status.Ok)
                    return status;
                tasks.Add(new Task(window, title.Length == 0 ? app : title, states));
            }

            _tasks.Set(tasks);
            return Status.Ok;
        }

        // The one in front goes away, as with other systems; any other comes there.
        private void Choose(Task task)
        {
            if ((task.States & WindowStates.Focused) != 0)
                _display.Minimize(task.Window);
            else
                _display.Activate(task.Window);
        }

        private void ToggleLauncher()
        {
            if (_launcher != null)
            {
                CloseLauncher();
                return;
            }

            _apps = new ListBox { Activated = StartSelected };
            _apps.Set(_launching.Apps());
            if (_apps.Count != 0)
                _apps.SelectedIndex = 0;
            _message = new Label(string.Empty);
            var buttons = Stack.Across().Add(new Button("Open", StartSelected));
            if (_power != null)
                buttons.Add(new Button("Restart", () => Ask(PowerRequest.Restart))).Add(new Button("Shut down", () => Ask(PowerRequest.TurnOff)));
            var locking = Stack.Across().Add(new Button("Lock", () => Leave(_display.LockScreen()))).Add(new Button("Screen lock…", () => Leave(_display.ChangeLock())));
            var programs = Stack.Across().Add(new Button("Files", () => OpenProgram(INativeApi.FilesName, SystemPrograms.Files)))
                .Add(new Button("Settings", () => OpenProgram(INativeApi.SettingsName, SystemPrograms.Settings)))
                .Add(new Button("Software", () => OpenProgram(INativeApi.SoftwareName, SystemPrograms.Software)));
            var all = Stack.Down().Add(new Label("Apps")).Add(_apps, fills: true).Add(_message).Add(programs).Add(locking).Add(buttons);
            all.Padding = -1;
            var status = GuiWindow.Open("launcher", LauncherWidth, Math.Min(LauncherHeight, _height - BarHeight), out _launcher, _theme, WindowKind.Popup, _changed);
            if (status != Status.Ok)
            {
                Debug.Print("no launcher: " + ((ulong)status).ToString());
                return;
            }

            _closesLauncher = false;
            _launcher.Content = all;
            _launcher.FocusChanged = hasFocus => _closesLauncher |= !hasFocus;
            _launcher.KeyPressed = key => _closesLauncher |= key.Code == KeyCode.Escape;
            _launcher.Surface.Focus(_apps);
            _launcher.Update();
        }

        private void CloseLauncher()
        {
            _launcher?.End();
            _launcher = null;
        }

        private void StartSelected()
        {
            if (_apps.Selected == null)
                return;
            var problem = _launching.Start(_apps.Selected);
            if (problem == null)
                _closesLauncher = true;
            else
                _message.Text = problem;
        }

        // Its window comes to the front, or Init starts it.
        private void OpenProgram(string name, ulong bit)
        {
            for (uint i = 0; i < MaxShown && _display.WindowAt(i, out var window, out var app, out _, out _) == Status.Ok; i++)
            {
                if (app != name)
                    continue;
                Leave(_display.Activate(window));
                return;
            }

            Leave(_programs.Signal(bit));
        }

        // Display asks for all that there is to know.
        private void Leave(Status status)
        {
            if (status == Status.Ok)
                _closesLauncher = true;
            else
                _message.Text = "That does not work now (" + ((ulong)status).ToString() + ")";
        }

        private void Ask(PowerRequest request)
        {
            var status = _power.Request(request);
            _message.Text = status == Status.Ok ? "Closing the apps…" : "That does not work now (" + ((ulong)status).ToString() + ")";
        }

        private void ShowTime()
        {
            if (_time.UtcNow(out var now) != Status.Ok)
                return;
            const ulong minute = 60_000_000_000;
            var minutes = (int)(now / minute % (24 * 60));
            var text = Two(minutes / 60) + ":" + Two(minutes % 60) + " UTC";
            if (_clock.Text != text)
                _clock.Text = text;
        }

        private static string Two(int number) => (number < 10 ? "0" : string.Empty) + number.ToString();
    }
}
