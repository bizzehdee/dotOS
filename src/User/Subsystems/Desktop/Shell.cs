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
    /// <summary>The windows of the desktop itself (#97), all for the app's thread (#218).</summary>
    internal sealed class Shell
    {
        private const ulong Minute = 60_000_000_000;
        private const ulong RetryNanoseconds = 250_000_000;
        private const int BarHeight = 36;
        private const int LauncherWidth = 384;
        private const int LauncherHeight = 400;
        private const int MaxShown = 64;                    // as many as Display has

        private readonly IDisplay _display;
        private readonly Launching _launching;
        private readonly ITime _time;
        private readonly IPower _power;                     // null in the shell's own tests
        private readonly Theme _theme;
        private AppSignal _changed;                         // Display's word about the windows
        private readonly Notification _programs;           // Init's, who starts what is opened (SystemPrograms)
        private readonly TaskList _tasks = new TaskList();
        private readonly Label _clock = new Label("     ");
        private Window _background;
        private GuiWindow _bar;
        private GuiWindow _launcher;                        // null while it is closed
        private ListBox _apps;
        private Label _message;
        private int _width;
        private int _height;

        public Shell(IDisplay display, Launching launching, ITime time, IPower power, Theme theme, Notification programs)
        {
            _display = display;
            _launching = launching;
            _time = time;
            _power = power;
            _theme = theme;
            _programs = programs;
        }

        /// <summary>Once there is a screen. Not Ok when it cannot be there.</summary>
        public Status Open(int width, int height)
        {
            _width = width;
            _height = height;
            _changed = App.Watch(Changed);
            var status = _changed == null ? Status.QuotaExceeded : _display.AsDesktop(_changed.Notification);
            if (status == Status.Ok)
                status = Window.Open("background", width, height, out _background, WindowKind.Background);
            if (status != Status.Ok)
                return status;
            Wallpaper.Paint(_background.Pixels, width, height);
            status = _background.Show();
            if (status == Status.Ok)
                status = GuiWindow.Open("bar", width, BarHeight, out _bar, _theme, WindowKind.Bar);
            if (status != Status.Ok)
                return status;
            _tasks.Chosen = Choose;
            var all = Stack.Across().Add(new Button("Apps", ToggleLauncher)).Add(_tasks, fills: true).Add(_clock);
            all.Padding = 4;
            _bar.Content = all;
            _background.Restored += BecomeDesktop;
            _background.Closed += () => Lost("background", _background.Failure);
            _bar.Closed += () => Lost("bar", _bar.Failure);
            ShowTime();
            _bar.Show();
            return Refresh();
        }

        // Init starts it again: half a desktop helps nobody.
        private static void Lost(string name, Status why)
        {
            Debug.Print("lost its " + name + ": " + ((ulong)why).ToString());
            App.Stop();
        }

        private void Changed(ulong bits)
        {
            if ((bits & IDisplay.LauncherBit) != 0)
                ToggleLauncher();
            if ((bits & IDisplay.WindowsBit) != 0 && Refresh() == Status.PeerDied)
                BecomeDesktop();
        }

        // Display was started again, or has another screen. The windows come back by themselves, but it has to know whose they are.
        private void BecomeDesktop()
        {
            var status = _display.AsDesktop(_changed.Notification);
            uint width = 0, height = 0;
            if (status == Status.Ok)
                status = _display.Size(out width, out height);
            if (status != Status.Ok)
                App.After(RetryNanoseconds, BecomeDesktop);
            else if (width != _width || height != _height)
                App.Stop();                                 // Init starts it again, for that size
            else
                Refresh();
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
                .Add(new Button("Software", () => OpenProgram(INativeApi.SoftwareName, SystemPrograms.Software)))
                .Add(new Button("Terminal", () => OpenProgram(INativeApi.TerminalName, SystemPrograms.Terminal, SystemPrograms.MostTerminals)));
            var all = Stack.Down().Add(new Label("Apps")).Add(_apps, fills: true).Add(_message).Add(programs).Add(locking).Add(buttons);
            all.Padding = -1;
            var status = GuiWindow.Open("launcher", LauncherWidth, Math.Min(LauncherHeight, _height - BarHeight), out _launcher, _theme, WindowKind.Popup);
            if (status != Status.Ok)
            {
                Debug.Print("no launcher: " + ((ulong)status).ToString());
                return;
            }

            _launcher.Content = all;
            _launcher.FocusChanged += hasFocus =>
            {
                if (!hasFocus)
                    CloseLauncher();
            };
            _launcher.KeyPressed += key =>
            {
                if (key.Code == KeyCode.Escape)
                    CloseLauncher();
            };
            _launcher.Closed += () => _launcher = null;
            _launcher.Surface.Focus(_apps);
        }

        private void CloseLauncher() => _launcher?.Close();

        private void StartSelected()
        {
            if (_apps.Selected == null)
                return;
            var problem = _launching.Start(_apps.Selected);
            if (problem == null)
                CloseLauncher();
            else
                _message.Text = problem;
        }

        // Its window comes to the front, or Init starts it.
        private void OpenProgram(string name, ulong bit, int most = 1)
        {
            ulong last = 0;
            for (uint i = 0; i < MaxShown && _display.WindowAt(i, out var window, out var app, out _, out _) == Status.Ok; i++)
            {
                if (app != name)
                    continue;
                last = window;
                most--;
            }

            Leave(most > 0 ? _programs.Signal(bit) : _display.Activate(last));
        }

        // Display asks for all that there is to know.
        private void Leave(Status status)
        {
            if (status == Status.Ok)
                CloseLauncher();
            else
                _message.Text = "That does not work now (" + ((ulong)status).ToString() + ")";
        }

        private void Ask(PowerRequest request)
        {
            var status = _power.Request(request);
            _message.Text = status == Status.Ok ? "Closing the apps…" : "That does not work now (" + ((ulong)status).ToString() + ")";
        }

        // Again when the next minute begins.
        private void ShowTime()
        {
            var status = _time.UtcNow(out var now);
            App.After(status == Status.Ok ? Minute - now % Minute : Minute, ShowTime);
            if (status != Status.Ok)
                return;
            var minutes = (int)(now / Minute % (24 * 60));
            var text = Two(minutes / 60) + ":" + Two(minutes % 60) + " UTC";
            if (_clock.Text != text)
                _clock.Text = text;
        }

        private static string Two(int number) => (number < 10 ? "0" : string.Empty) + number.ToString();
    }
}
