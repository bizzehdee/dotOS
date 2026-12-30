using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.Gui
{
    /// <summary>
    /// Asks for a file in one directory and those in it, over the window. It gives a path within that directory and opens nothing: with <c>NativeApi.Data</c> it shows the app's
    /// own files, which are all that an app reaches by itself.
    /// </summary>
    public sealed class FileDialog : Widget
    {
        private const int MostEntries = 4096;
        private const int LargestWidth = 480;
        private const int LargestHeight = 360;
        private const string Up = "..";

        private readonly OpenedDirectory _root;
        private readonly Action<string> _chosen;
        private readonly bool _isSaving;
        private readonly Panel _panel;
        private readonly Label _place = new Label(string.Empty);
        private readonly Label _message = new Label(string.Empty);
        private readonly ListBox _list = new ListBox();
        private readonly TextBox _name = new TextBox(30);
        private readonly List<bool> _areDirectories = new List<bool>();
        private string _directory = string.Empty;   // within the root, without a slash at either end
        private string _replacing;                  // the person was told that this one is there

        private FileDialog(OpenedDirectory root, string title, string name, bool isSaving, Action<string> chosen)
        {
            _root = root;
            _isSaving = isSaving;
            _chosen = chosen;
            _name.Text = name ?? string.Empty;
            _name.Submitted = Accept;
            _name.Edited = () => Say(string.Empty);
            _list.SelectionChanged = Take;
            _list.Activated = Accept;
            var buttons = Stack.Across().Add(_message, fills: true).Add(new Button("Cancel", Cancel)).Add(new Button(isSaving ? "Save" : "Open", Accept));
            _panel = Stack.Down().Add(new Label(title)).Add(_place).Add(_list, fills: true).Add(_name).Add(buttons);
            _panel.Padding = -1;
            Adopt(_panel);
        }

        public override int ChildCount => 1;

        /// <param name="root">Stays the caller's, and open until the dialog is closed.</param>
        /// <param name="chosen">Gets the path of a file that was there a moment ago. Not called when the person cancels.</param>
        public static void Open(Surface surface, OpenedDirectory root, Action<string> chosen) => Show(surface, new FileDialog(root, "Open a file", null, false, chosen));

        /// <param name="name">What is proposed.</param>
        /// <param name="chosen">Gets the path of a file to write; the person has agreed when there is one of that name.</param>
        public static void Save(Surface surface, OpenedDirectory root, string name, Action<string> chosen) =>
            Show(surface, new FileDialog(root, "Save as", name, true, chosen));

        public override Widget ChildAt(int index) => _panel;

        public override Size Measure(int width) => default;

        public override void Paint(Canvas canvas)
        {
            canvas.Fill(new Rect(0, 0, Bounds.Width, Bounds.Height), Theme.Shade);
            canvas.FillRound(_panel.Bounds, Theme.Radius, Theme.Background, Theme.Edge);
        }

        public override bool KeyDown(KeyPress key)
        {
            if (key.Code != KeyCode.Escape)
                return false;
            Cancel();
            return true;
        }

        protected override void Arrange()
        {
            var width = Math.Min(LargestWidth, Bounds.Width - (2 * Theme.Space));
            var height = Math.Min(LargestHeight, Bounds.Height - (2 * Theme.Space));
            _panel.Place(new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, Math.Max(0, width), Math.Max(0, height)));
        }

        private static void Show(Surface surface, FileDialog dialog)
        {
            surface.Open(dialog);
            dialog.List();
            surface.Focus(dialog._isSaving ? dialog._name : dialog._list);
            if (dialog._isSaving)
                dialog._name.Select(0, dialog._name.Text.Length);
        }

        private void Cancel() => Surface?.Close(this);

        private void Say(string message)
        {
            _message.Text = message;
            _replacing = null;
        }

        // Directories first, and by name.
        private void List()
        {
            Say(string.Empty);
            _place.Text = "/" + _directory;
            var directories = new List<string>();
            var files = new List<string>();
            var opened = _root;
            var status = _directory.Length == 0 ? Status.Ok : _root.OpenDirectory(_directory, FileRights.Read, out opened);
            for (var position = 0UL; status == Status.Ok;)
            {
                status = opened.Next(ref position, out var entry);
                if (status == Status.Ok && (entry.IsDirectory ? directories : files) is var to && directories.Count + files.Count < MostEntries)
                    to.Add(entry.Name);
            }

            if (opened != null && opened != _root)
                opened.Close();
            if (status != Status.NotFound)
                Say("Cannot be read");
            else if (directories.Count + files.Count >= MostEntries)
                Say("Not all are shown");
            directories.Sort();
            files.Sort();
            var lines = new List<string>();
            _areDirectories.Clear();
            if (_directory.Length != 0)
            {
                lines.Add(Up);
                _areDirectories.Add(true);
            }

            foreach (var name in directories)
            {
                lines.Add(name + "/");
                _areDirectories.Add(true);
            }

            foreach (var name in files)
            {
                lines.Add(name);
                _areDirectories.Add(false);
            }

            _list.Set(lines);
        }

        private void Take()
        {
            if (_list.SelectedIndex < 0)
                return;
            // Whoever saves keeps the name that they typed.
            if (!_areDirectories[_list.SelectedIndex])
                _name.Text = _list.Selected;
            else if (!_isSaving)
                _name.Text = string.Empty;
            Say(string.Empty);
        }

        private void Accept()
        {
            var at = _list.SelectedIndex;
            // A directory in the list, unless there is a name for a file.
            if (at >= 0 && _areDirectories[at] && (_list.HasFocus || _name.Text.Trim().Length == 0))
            {
                Enter(_list.Selected);
                return;
            }

            var name = _name.Text.Trim();
            if (name.Length == 0)
            {
                Say(_isSaving ? "Type a name" : "Choose a file");
                return;
            }

            if (name == "." || name == Up || name.Contains('/') || name.Contains('\\'))
            {
                Say("Not a name");
                return;
            }

            var path = _directory.Length == 0 ? name : _directory + "/" + name;
            var status = _root.Stat(path, out var entry);
            if (status == Status.Ok && entry.IsDirectory)
            {
                Enter(name);
                return;
            }

            if (status == Status.NotFound && !_isSaving)
            {
                Say("There is no such file");
                return;
            }

            if (status != Status.Ok && status != Status.NotFound)
            {
                Say(status == Status.InvalidArgument ? "Not a name" : "Cannot be read");
                return;
            }

            if (status == Status.Ok && _isSaving && _replacing != path)
            {
                Say("It exists. Again to replace it");
                _replacing = path;
                return;
            }

            // Closed first: whoever is told may open another one.
            Surface.Close(this);
            _chosen(path);
        }

        private void Enter(string name)
        {
            if (name == Up)
            {
                var slash = _directory.LastIndexOf('/');
                _directory = slash < 0 ? string.Empty : _directory.Substring(0, slash);
            }
            else
            {
                name = name.TrimEnd('/');
                _directory = _directory.Length == 0 ? name : _directory + "/" + name;
            }

            if (!_isSaving)
                _name.Text = string.Empty;
            List();
            Surface.Focus(_list);
        }
    }
}
