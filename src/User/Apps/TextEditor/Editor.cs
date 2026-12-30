using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.TextEditor
{
    /// <summary>The editor's window: one text, the file that it came from while that is open, and what the person does with both.</summary>
    internal sealed class Editor
    {
        public const int MaxBytes = 1 << 20;
        private const int MaxShownName = 40;          // a title has room for 64 characters
        private const string Name = "Text Editor";
        private const string Unnamed = "Untitled";
        private const string Proposed = "text.txt";

        private readonly GuiWindow _window;
        private readonly TextArea _text = new TextArea { MaxLength = MaxBytes };
        private readonly Label _message = new Label(string.Empty);
        private TextFormat _format = TextFormat.Usual;
        private OpenedFile? _file;                   // null until there is one to save to
        private string _name = Unnamed;
        private bool _isChanged;

        public Editor(GuiWindow window)
        {
            _window = window;
            _text.Edited = () => SetChanged(true);
            var menus = new MenuBar(
                new Menu("File", new MenuItem("New", () => Leave(Clear), KeyCode.N), new MenuItem("Open…", () => Leave(Open), KeyCode.O), new MenuItem("Save", () => Save(null), KeyCode.S),
                    new MenuItem("Save as…", () => SaveAs(null)), new MenuItem("Quit", () => Leave(_window.Close), KeyCode.Q)),
                new Menu("Edit", new MenuItem("Undo", _text.Undo, KeyCode.Z), new MenuItem("Redo", _text.Redo, KeyCode.Y), new MenuItem("Cut", _text.Cut, KeyCode.X),
                    new MenuItem("Copy", _text.Copy, KeyCode.C), new MenuItem("Paste", _text.Paste, KeyCode.V), new MenuItem("Select all", _text.SelectAll, KeyCode.A)));
            var all = Stack.Down().Add(menus).Add(_text, fills: true).Add(_message);
            all.Spacing = 0;
            window.Content = all;
            window.CloseRequested += request =>
            {
                if (!_isChanged)
                    return;
                request.Cancel();
                Leave(window.Close);
            };
            window.Surface.Focus(_text);
            ShowTitle();
        }

        /// <summary>Gives up the file.</summary>
        public void End()
        {
            _file?.Close();
            _file = null;
        }

        // Does it, once what was typed is saved or the person does not want it.
        private void Leave(Action next)
        {
            if (!_isChanged)
            {
                next();
                return;
            }

            if (_window.Surface.HasOverlay)
                return;                             // it was asked already
            Question.Ask(_window.Surface, "Save the changes to " + _name + "?", answer =>
            {
                if (answer == 0)
                    Save(next);
                else if (answer == 1)
                    next();
            }, "Save", "Discard", "Cancel");
        }

        private void Clear() => Show(string.Empty, TextFormat.Usual, null, Unnamed);

        private void Show(string text, TextFormat format, OpenedFile? file, string name)
        {
            End();
            _text.Text = text;
            _format = format;
            _file = file;
            _name = name;
            SetChanged(false);
            ShowTitle();
            Say(string.Empty);
        }

        private void Open()
        {
            var status = _window.PickFile(PickKind.Change, string.Empty, (file, name) =>
            {
                if (file == null)
                    return;
                var problem = Read(file, name);
                if (problem == null)
                    return;
                file.Close();
                Say(problem);
            });
            if (status != Status.Ok)
                Say("No file can be picked now");
        }

        // Null when it is shown. The text that is there stays otherwise.
        private string? Read(OpenedFile file, string name)
        {
            var status = file.Length(out var length);
            if (status == Status.Ok && length > MaxBytes)
                return name + " is too large";
            var bytes = new byte[length];
            var read = 0;
            if (status == Status.Ok)
                status = file.Read(bytes, out read);
            if (status != Status.Ok)
                return name + " cannot be read (" + ((ulong)status).ToString() + ")";
            if (!TextFormat.TryRead(new ReadOnlySpan<byte>(bytes).Slice(0, read), out var text, out var format))
                return name + " is not UTF-8 text";
            Show(text, format, file, name);
            Debug.Print("opened a text");
            return null;
        }

        /// <param name="next">What to do once it is saved; null for nothing.</param>
        private void Save(Action? next)
        {
            if (_file == null)
            {
                SaveAs(next);
                return;
            }

            if (Write(_file, _name))
                next?.Invoke();
        }

        private void SaveAs(Action? next)
        {
            var status = _window.PickFile(PickKind.Save, _name == Unnamed ? Proposed : _name, (file, name) =>
            {
                if (file == null)
                    return;
                if (!Write(file, name))
                {
                    file.Close();
                    return;
                }

                End();
                _file = file;
                _name = name;
                ShowTitle();
                next?.Invoke();
            });
            if (status != Status.Ok)
                Say("No file can be picked now");
        }

        private bool Write(OpenedFile file, string name)
        {
            var bytes = _format.Write(_text.Text);
            // It could not be opened again.
            if (bytes.Length > MaxBytes)
            {
                Say("The text is too long to save");
                return false;
            }

            var status = file.Length(out var before);
            // Room for all of it first: on a full disk the file stays as it was.
            if (status == Status.Ok && before < (ulong)bytes.Length)
                status = file.SetLength((ulong)bytes.Length);
            if (status != Status.Ok)
            {
                Say(status == Status.NoSpace ? "Not saved: the disk is full" : "Not saved (" + ((ulong)status).ToString() + ")");
                return false;
            }

            file.Seek(0);
            status = file.Write(bytes);
            if (status == Status.Ok && before > (ulong)bytes.Length)
                status = file.SetLength((ulong)bytes.Length);
            if (status == Status.Ok)
                status = file.Flush();
            if (status != Status.Ok)
            {
                Say("Not all of it was saved (" + ((ulong)status).ToString() + "): save it elsewhere");
                return false;
            }

            SetChanged(false);
            Say("Saved " + name);
            Debug.Print("saved a text");
            return true;
        }

        private void SetChanged(bool isChanged)
        {
            if (isChanged)
                _message.Text = string.Empty;
            if (isChanged == _isChanged)
                return;
            _isChanged = isChanged;
            ShowTitle();
        }

        private void ShowTitle()
        {
            var name = _name.Length <= MaxShownName ? _name : _name.Substring(0, MaxShownName) + "…";
            _window.SetTitle((_isChanged ? "*" : string.Empty) + name + " - " + Name);
        }

        private void Say(string message) => _message.Text = message;
    }
}
