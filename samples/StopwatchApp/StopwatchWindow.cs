#nullable enable
using System;
using DotOS.Api;
using DotOS.Gui;

namespace DotOS.Samples.StopwatchApp
{
    /// <summary>What is in the window.</summary>
    public sealed class StopwatchWindow
    {
        private const ulong Tenth = 100_000_000;

        private readonly Stopwatch _watch;
        private readonly Label _time = new Label(Stopwatch.Text(0));
        private readonly ListBox _laps = new ListBox();
        private readonly Button _start;
        private AppTimer? _timer;

        public StopwatchWindow(GuiWindow window, Func<ulong> now)
        {
            _watch = new Stopwatch(now);
            _start = new Button("Start", StartOrStop);
            var buttons = Stack.Across().Add(_start).Add(new Button("Lap", Lap)).Add(new Button("Reset", Reset));
            var all = Stack.Down().Add(_time).Add(buttons).Add(_laps, fills: true);
            all.Padding = -1;
            window.Content = all;
            window.Surface.Focus(_start);
        }

        public string Time => _time.Text;

        public int Laps => _laps.Count;

        private void StartOrStop()
        {
            if (_watch.IsRunning)
            {
                _watch.Stop();
                _timer?.Cancel();           // a stopped watch needs no processor
            }
            else
            {
                _watch.Start();
                _timer = App.Every(Tenth, Show);
            }

            _start.Text = _watch.IsRunning ? "Stop" : "Start";
            Show();
        }

        private void Lap() => _laps.Add($"{_laps.Count + 1}.  {Stopwatch.Text(_watch.Elapsed)}");

        private void Reset()
        {
            _watch.Reset();
            _laps.Set(Array.Empty<string>());
            Show();
        }

        private void Show() => _time.Text = Stopwatch.Text(_watch.Elapsed);
    }
}
