using System;
using System.Collections.Generic;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>A line of a <see cref="Menu"/>.</summary>
    public sealed class MenuItem
    {
        /// <param name="shortcut">Control and this key do the same; a letter, or None.</param>
        public MenuItem(string text, Action chosen, KeyCode shortcut = KeyCode.None)
        {
            Text = text ?? string.Empty;
            Chosen = chosen;
            Shortcut = shortcut >= KeyCode.A && shortcut <= KeyCode.Z ? shortcut : KeyCode.None;
            ShortcutText = Shortcut == KeyCode.None ? string.Empty : "Ctrl+" + new string((char)('A' + (Shortcut - KeyCode.A)), 1);
        }

        public string Text { get; }

        public Action Chosen { get; }

        public KeyCode Shortcut { get; }

        public bool IsEnabled { get; set; } = true;

        internal string ShortcutText { get; }
    }

    public sealed class Menu
    {
        public Menu(string title, params MenuItem[] items)
        {
            Title = title ?? string.Empty;
            Items = items;
        }

        public string Title { get; }

        public MenuItem[] Items { get; }
    }

    /// <summary>
    /// The menus along the top of a window. F10 opens the first one, the arrows move, Enter chooses and Escape closes. Its shortcuts work while nothing is open above the
    /// window's content.
    /// </summary>
    public sealed class MenuBar : Widget
    {
        private readonly List<Menu> _menus = new List<Menu>();
        private Popup _open;

        public MenuBar(params Menu[] menus) => _menus.AddRange(menus);

        public override Size Measure(int width)
        {
            var wide = 0;
            for (var i = 0; i < _menus.Count; i++)
                wide += TitleWidth(i);
            return new Size(Math.Min(width, wide), Theme.Text.LineHeight + Theme.Space);
        }

        public override void Paint(Canvas canvas)
        {
            canvas.Fill(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.Button);
            var x = 0;
            for (var i = 0; i < _menus.Count; i++)
            {
                var width = TitleWidth(i);
                var isOpen = _open?.Index == i;
                if (isOpen)
                    canvas.Fill(new Rect(x, 0, width, Bounds.Height), Theme.Accent);
                canvas.Text(Theme.Text, _menus[i].Title, x + Theme.Space, Theme.Space / 2, isOpen ? Theme.OnAccent : Theme.Foreground);
                x += width;
            }
        }

        public override bool PointerDown(int x, int y, Modifiers modifiers)
        {
            var at = TitleAt(x);
            if (at >= 0)
                OpenMenu(at, isByKey: false);
            return false;
        }

        public override bool Shortcut(KeyPress key)
        {
            if (key.Code == KeyCode.F10 && _menus.Count != 0)
            {
                OpenMenu(0, isByKey: true);
                return true;
            }

            if (!key.Has(Modifiers.Control) || key.Has(Modifiers.Alt) || key.Code == KeyCode.None)
                return false;
            foreach (var menu in _menus)
            {
                foreach (var item in menu.Items)
                {
                    if (item.Shortcut != key.Code || !item.IsEnabled)
                        continue;
                    item.Chosen?.Invoke();
                    return true;
                }
            }

            return false;
        }

        private int TitleWidth(int index) => Theme.Text.Measure(_menus[index].Title) + (2 * Theme.Space);

        private int TitleAt(int x)
        {
            for (var i = 0; x >= 0 && i < _menus.Count; i++)
            {
                x -= TitleWidth(i);
                if (x < 0)
                    return i;
            }

            return -1;
        }

        private void OpenMenu(int index, bool isByKey)
        {
            CloseMenu();
            if (Surface == null)
                return;
            _open = new Popup(this, index, isByKey);
            Surface.Open(_open);
            Invalidate();
        }

        private void CloseMenu()
        {
            var open = _open;
            _open = null;
            if (open == null)
                return;
            open.Surface?.Close(open);
            Invalidate();
        }

        // An open menu. It covers the window, to know of clicks beside it, and paints only itself.
        private sealed class Popup : Widget
        {
            private readonly MenuBar _bar;
            private readonly Menu _menu;
            private Rect _list;
            private int _chosen = -1;

            public Popup(MenuBar bar, int index, bool isByKey)
            {
                _bar = bar;
                _menu = bar._menus[index];
                Index = index;
                if (isByKey)
                    Step(1);
            }

            public int Index { get; }

            private int RowHeight => Theme.Text.LineHeight + Theme.Space;

            public override Size Measure(int width) => default;

            public override void Paint(Canvas canvas)
            {
                canvas.Fill(_list, Theme.Field);
                canvas.Frame(_list, Theme.Edge);
                for (var i = 0; i < _menu.Items.Length; i++)
                {
                    var item = _menu.Items[i];
                    var row = new Rect(_list.Left + 1, _list.Top + 1 + (i * RowHeight), _list.Width - 2, RowHeight);
                    if (i == _chosen)
                        canvas.Fill(row, Theme.Accent);
                    var colour = !item.IsEnabled ? Theme.Faint : i == _chosen ? Theme.OnAccent : Theme.Foreground;
                    var top = row.Top + (Theme.Space / 2);
                    canvas.Text(Theme.Text, item.Text, row.Left + Theme.Space, top, colour);
                    canvas.Text(Theme.Text, item.ShortcutText, row.Right - Theme.Space - Theme.Text.Measure(item.ShortcutText), top, colour);
                }
            }

            public override bool KeyDown(KeyPress key)
            {
                switch (key.Code)
                {
                    case KeyCode.Escape:
                    case KeyCode.F10:
                        _bar.CloseMenu();
                        break;
                    case KeyCode.Down:
                        Step(1);
                        break;
                    case KeyCode.Up:
                        Step(-1);
                        break;
                    case KeyCode.Left:
                        _bar.OpenMenu((Index == 0 ? _bar._menus.Count : Index) - 1, isByKey: true);
                        break;
                    case KeyCode.Right:
                        _bar.OpenMenu((Index + 1) % _bar._menus.Count, isByKey: true);
                        break;
                    case KeyCode.Enter:
                    case KeyCode.Space:
                        Choose();
                        break;
                }

                // Nothing goes past an open menu.
                return true;
            }

            public override bool PointerDown(int x, int y, Modifiers modifiers)
            {
                if (_list.Contains(x, y))
                {
                    PointerMove(x, y);
                    return true;
                }

                var bar = _bar.OnSurface();
                var title = bar.Contains(x, y) ? _bar.TitleAt(x - bar.Left) : -1;
                if (title >= 0 && title != Index)
                    _bar.OpenMenu(title, isByKey: false);
                else
                    _bar.CloseMenu();
                return false;
            }

            public override void PointerMove(int x, int y)
            {
                var row = _list.Contains(x, y) ? (y - _list.Top - 1) / RowHeight : -1;
                if (row >= _menu.Items.Length || (row >= 0 && !_menu.Items[row].IsEnabled))
                    row = -1;
                if (row == _chosen)
                    return;
                _chosen = row;
                Invalidate(_list);
            }

            public override void PointerUp(int x, int y)
            {
                PointerMove(x, y);
                Choose();
            }

            protected override void Arrange()
            {
                var width = 0;
                foreach (var item in _menu.Items)
                    width = Math.Max(width, Theme.Text.Measure(item.Text) + (item.Shortcut == KeyCode.None ? 0 : Theme.Text.Measure(item.ShortcutText) + (3 * Theme.Space)));
                width += (2 * Theme.Space) + 2;
                var bar = _bar.OnSurface();
                var left = bar.Left;
                for (var i = 0; i < Index; i++)
                    left += _bar.TitleWidth(i);
                _list = new Rect(Math.Max(0, Math.Min(left, Bounds.Width - width)), bar.Bottom, width, (_menu.Items.Length * RowHeight) + 2);
            }

            // To the next one that can be used, round and round.
            private void Step(int by)
            {
                var count = _menu.Items.Length;
                var at = _chosen < 0 && by < 0 ? 0 : _chosen;
                for (var i = 0; i < count; i++)
                {
                    at = (at + by + count) % count;
                    if (!_menu.Items[at].IsEnabled)
                        continue;
                    _chosen = at;
                    break;
                }

                Invalidate(_list);
            }

            private void Choose()
            {
                if (_chosen < 0)
                    return;
                var item = _menu.Items[_chosen];
                // Closed first: what it does may open something.
                _bar.CloseMenu();
                item.Chosen?.Invoke();
            }
        }
    }
}
