using System;
using System.Collections.Generic;
using DotOS.Gui;
using DotOS.Interfaces;

namespace DotOS.DesktopSubsystem
{
    /// <summary>A window of an app, as the bar shows it.</summary>
    internal readonly struct Task
    {
        public Task(ulong window, string text, WindowStates states)
        {
            Window = window;
            Text = text;
            States = states;
        }

        public ulong Window { get; }

        public string Text { get; }

        public WindowStates States { get; }
    }

    /// <summary>The open windows, next to each other (#97). They are narrower when there are more, so that all are there.</summary>
    internal sealed class TaskList : Widget
    {
        private const int WidestTask = 180;
        private const int Gap = 4;
        private const string Cut = "…";

        private List<Task> _tasks = new List<Task>();

        public Action<Task> Chosen { get; set; }

        public void Set(List<Task> tasks)
        {
            var isSame = tasks.Count == _tasks.Count;
            for (var i = 0; isSame && i < tasks.Count; i++)
                isSame = tasks[i].Window == _tasks[i].Window && tasks[i].Text == _tasks[i].Text && tasks[i].States == _tasks[i].States;
            _tasks = tasks;
            if (!isSame)
                Invalidate();
        }

        public override Size Measure(int width) => new Size(0, Theme.Text.LineHeight + Theme.Space);

        public override void Paint(Canvas canvas)
        {
            for (var i = 0; i < _tasks.Count; i++)
            {
                var task = _tasks[i];
                var area = new Rect(i * Step, 0, Step - Gap, Bounds.Height);
                var isFocused = (task.States & WindowStates.Focused) != 0;
                canvas.FillRound(area, Theme.Radius, isFocused ? Theme.Accent : Theme.Button);
                var ink = isFocused ? Theme.OnAccent : (task.States & WindowStates.Minimized) != 0 ? Theme.Faint : Theme.Foreground;
                canvas.Text(Theme.Text, Fit(task.Text, area.Width - 2 * Theme.Space).AsSpan(), area.Left + Theme.Space, (Bounds.Height - Theme.Text.LineHeight) / 2, ink);
            }
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            var index = x < 0 || Step == 0 ? -1 : x / Step;
            if (index < 0 || index >= _tasks.Count || x % Step >= Step - Gap)
                return false;
            Chosen?.Invoke(_tasks[index]);
            return true;
        }

        private int Step => _tasks.Count == 0 ? 0 : Math.Min(WidestTask, Bounds.Width / _tasks.Count);

        private string Fit(string text, int width)
        {
            if (Theme.Text.Measure(text.AsSpan()) <= width)
                return text;
            for (var length = text.Length - 1; length > 0; length--)
            {
                var part = text.Substring(0, length) + Cut;
                if (Theme.Text.Measure(part.AsSpan()) <= width)
                    return part;
            }

            return string.Empty;
        }
    }
}
