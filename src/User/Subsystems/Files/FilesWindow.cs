#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;

namespace DotOS.FilesSubsystem
{
    /// <summary>The window of Files (#99): one folder, and what the person does with what is in it. What takes long runs beside it, one thing at a time. Tested on the host.</summary>
    internal sealed class FilesWindow
    {
        private const int Width = 560;
        private const int Height = 420;
        private const int MostShown = 4096;
        private const ulong ProgressNanoseconds = 200_000_000;
        private const string Home = "/Home";
        private const string Volumes = "/Volumes";

        // The system goes by these names.
        private static readonly string[] s_fixed = { Home, Volumes, "/System", "/Apps", "/Data" };

        private readonly GuiWindow _window;
        private readonly OpenedDirectory _files;
        private readonly FileWork _work;
        private AppTimer? _progress;                        // while something runs
        private readonly Label _place = new Label(string.Empty);
        private readonly ListBox _list = new ListBox(12);
        private readonly Label _details = new Label(" ");
        private readonly Label _message = new Label(" ") { Wraps = true };
        private readonly Button _stop;
        private readonly List<FileEntry> _shown = new List<FileEntry>();
        private string _directory = "/";
        private string? _held;                              // what was cut or copied
        private bool _isCut;
        private bool _isBusy;

        private FilesWindow(GuiWindow window, OpenedDirectory files, FileWork work)
        {
            _window = window;
            _files = files;
            _work = work;
            _stop = new Button("Stop", () => _work.Stop()) { IsVisible = false };
            _list.Activated = Enter;
            _list.SelectionChanged = ShowDetails;
            var menus = new MenuBar(
                new Menu("File", new MenuItem("New folder…", AskForFolder, KeyCode.N), new MenuItem("Rename…", AskForName, KeyCode.R), new MenuItem("Remove…", AskToRemove, KeyCode.D),
                    new MenuItem("Close", window.Close, KeyCode.Q)),
                new Menu("Edit", new MenuItem("Cut", () => Hold(true), KeyCode.X), new MenuItem("Copy", () => Hold(false), KeyCode.C), new MenuItem("Paste", Paste, KeyCode.V)),
                new Menu("Go", new MenuItem("Up", Up, KeyCode.U), new MenuItem("Home", () => Show(Home, null), KeyCode.H), new MenuItem("Disks", () => Show(Volumes, null), KeyCode.L),
                    new MenuItem("Look again", () => Show(_directory, Selected?.Name), KeyCode.E)));
            var place = Stack.Across().Add(new Button("Up", Up)).Add(_place, fills: true);
            var body = Stack.Down().Add(place).Add(_list, fills: true).Add(_details).Add(Stack.Across().Add(_message, fills: true).Add(_stop));
            body.Padding = -1;
            var all = Stack.Down().Add(menus).Add(body, fills: true);
            all.Spacing = 0;
            window.Content = all;
            window.Surface.Focus(_list);
            window.KeyPressed += Press;
            window.Closed += _work.Stop;
            // Somebody else may have changed it meanwhile.
            window.FocusChanged += hasFocus =>
            {
                if (hasFocus && !_isBusy)
                    Show(_directory, Selected?.Name);
            };
        }

        public bool IsClosed => _window.IsClosed;

        /// <summary>Something runs beside it.</summary>
        public bool IsBusy => _isBusy;

        public string Directory => _directory;

        /// <summary>What is written below everything.</summary>
        public string Message => _message.Text;

        /// <summary>What is written of the one that is chosen.</summary>
        public string Details => _details.Text;

        private FileEntry? Selected => _list.SelectedIndex < 0 ? null : _shown[_list.SelectedIndex];

        /// <param name="files">The directory <c>/</c>.</param>
        public static Status Open(OpenedDirectory files, FileWork work, Theme? theme, out FilesWindow? opened)
        {
            opened = null;
            var status = GuiWindow.Open("Files", Width, Height, out var window, theme);
            if (status != Status.Ok)
                return status;
            opened = new FilesWindow(window, files, work);
            opened.Show(Home, null);
            return Status.Ok;
        }

        public void Show() => _window.Show();

        public void Close() => _window.Close();

        // What was begun is done.
        private void Finish(string result)
        {
            _progress?.Cancel();
            _isBusy = false;
            if (IsClosed)
                return;
            _stop.IsVisible = false;
            Show(_directory, Selected?.Name);
            _message.Text = result;
        }

        private void Press(KeyPress key)
        {
            if (_window.Surface.HasOverlay)
                return;
            if (key.Code == KeyCode.Backspace)
                Up();
            else if (key.Code == KeyCode.Delete)
                AskToRemove();
        }

        // The folder, or the next one above that is there.
        private void Show(string directory, string? selected)
        {
            var status = _files.OpenDirectory(directory, FileRights.Read, out var opened);
            while (status is Status.NotFound or Status.WrongType or Status.DeviceRemoved && directory != "/")
            {
                directory = FilePath.DirectoryOf(directory);
                status = _files.OpenDirectory(directory, FileRights.Read, out opened);
            }

            _message.Text = " ";
            _directory = directory;
            _place.Text = directory;
            _shown.Clear();
            ulong position = 0;
            while (status == Status.Ok && _shown.Count < MostShown && (status = opened.Next(ref position, out var entry)) == Status.Ok)
                _shown.Add(entry);
            opened?.Close();
            if (status == Status.Ok)
                _message.Text = "There is more here than is shown.";
            else if (status != Status.NotFound)
                _message.Text = "This cannot be read (" + ((ulong)status).ToString() + ").";
            // Folders first, and by name.
            _shown.Sort((a, b) => a.IsDirectory != b.IsDirectory ? (a.IsDirectory ? -1 : 1) : string.CompareOrdinal(a.Name, b.Name));
            var lines = new List<string>();
            var at = 0;
            for (var i = 0; i < _shown.Count; i++)
            {
                lines.Add(_shown[i].Name + (_shown[i].IsDirectory ? "/" : string.Empty));
                if (_shown[i].Name == selected)
                    at = i;
            }

            _list.Set(lines);
            _list.SelectedIndex = at;
            ShowDetails();
        }

        private void ShowDetails()
        {
            var entry = Selected;
            _details.Text = entry == null ? "Nothing is in here" : (entry.IsDirectory ? "Folder" : Size(entry.Length)) + (entry.Modified == 0 ? string.Empty : ", changed " + UtcText.Format(entry.Modified));
        }

        private static string Size(ulong bytes)
        {
            const ulong step = 1024;
            if (bytes < 10 * step)
                return bytes.ToString() + " bytes";
            bytes = (bytes + (step / 2)) / step;
            if (bytes < 10 * step)
                return bytes.ToString() + " KiB";
            bytes = (bytes + (step / 2)) / step;
            return bytes < 10 * step ? bytes.ToString() + " MiB" : ((bytes + (step / 2)) / step).ToString() + " GiB";
        }

        private void Up()
        {
            if (_directory != "/")
                Show(FilePath.DirectoryOf(_directory), FilePath.NameIn(_directory));
        }

        private void Enter()
        {
            if (Selected is not { } entry)
                return;
            if (entry.IsDirectory)
                Show(FilePath.Join(_directory, entry.Name), null);
            else
                _message.Text = "Open it from an app, such as Text Editor for a text.";
        }

        private void AskForFolder()
        {
            if (!IsFree())
                return;
            Question.AskText(_window.Surface, "What is the new folder called?", string.Empty, name =>
            {
                if (name != null)
                    Do(() => _work.MakeDirectory(_directory, name.Trim()), name.Trim());
            }, "Make it");
        }

        private void AskForName()
        {
            if (!IsFree() || Changeable() is not { } entry)
                return;
            Question.AskText(_window.Surface, "What is " + entry.Name + " to be called?", entry.Name, name =>
            {
                if (name != null && name.Trim() != entry.Name)
                    Do(() => _work.Rename(FilePath.Join(_directory, entry.Name), name.Trim()), name.Trim());
            }, "Rename");
        }

        private void AskToRemove()
        {
            if (!IsFree() || Changeable() is not { } entry)
                return;
            var path = FilePath.Join(_directory, entry.Name);
            Question.Ask(_window.Surface, "Remove " + entry.Name + (entry.IsDirectory ? " and all that is in it" : string.Empty) + "? It cannot be brought back.", answer =>
            {
                if (answer == 1)
                    Run(() => _work.Remove(path));
            }, "Keep it", "Remove");
        }

        private void Hold(bool isCut)
        {
            var entry = isCut ? Changeable() : Selected;
            if (entry == null)
                return;
            _held = FilePath.Join(_directory, entry.Name);
            _isCut = isCut;
            _message.Text = entry.Name + (isCut ? " is moved to where you paste it." : " is copied to where you paste it.");
        }

        private void Paste()
        {
            if (!IsFree())
                return;
            if (_held == null)
            {
                _message.Text = "Cut or copy something first.";
                return;
            }

            var from = _held;
            var name = FilePath.NameIn(from);
            var to = FilePath.Join(_directory, name);
            if (_files.Stat(to, out var there) != Status.Ok)
            {
                Put(from, to, replaces: false);
                return;
            }

            // Pasted where it is: another copy of it, or nothing to do.
            if (from == to)
            {
                if (!_isCut)
                    Put(from, FilePath.Join(_directory, _work.FreeName(_directory, name)), replaces: false);
                return;
            }

            void KeepBoth() => Put(from, FilePath.Join(_directory, _work.FreeName(_directory, name)), replaces: false);
            // A folder is not replaced: what is only in the old one would be lost.
            if (there.IsDirectory || _files.Stat(from, out var held) != Status.Ok || held.IsDirectory)
            {
                Question.Ask(_window.Surface, "There is " + name + " here already.", answer =>
                {
                    if (answer == 0)
                        KeepBoth();
                }, "Keep both", "Cancel");
                return;
            }

            Question.Ask(_window.Surface, "There is " + name + " here already.", answer =>
            {
                if (answer == 0)
                    KeepBoth();
                else if (answer == 1)
                    Put(from, to, replaces: true);
            }, "Keep both", "Replace it", "Cancel");
        }

        private void Put(string from, string to, bool replaces)
        {
            var isCut = _isCut;
            // It is not there any more.
            if (isCut)
                _held = null;
            Run(() => isCut ? _work.Move(from, to, replaces) : _work.Copy(from, to, replaces));
        }

        private FileEntry? Changeable()
        {
            if (Selected is not { } entry)
                return null;
            var path = FilePath.Join(_directory, entry.Name);
            if (_directory != Volumes && Array.IndexOf(s_fixed, path) < 0)
                return entry;
            _message.Text = entry.Name + (_directory == Volumes ? " is a disk." : " is needed by the system.");
            return null;
        }

        private bool IsFree()
        {
            if (_isBusy)
                _message.Text = "One thing at a time.";
            return !_isBusy;
        }

        // At once.
        private void Do(Func<string> action, string selected)
        {
            var result = action();
            Show(_directory, selected);
            _message.Text = result;
        }

        private void Run(Func<string> action)
        {
            _work.Reset();
            _isBusy = true;
            _stop.IsVisible = true;
            _message.Text = "Working…";
            _progress = App.Every(ProgressNanoseconds, () =>
            {
                if (_work.Progress.Length != 0)
                    _message.Text = _work.Progress;
            });
            if (App.RunInBackground(action, Finish) != Status.Ok)
                Finish("There is no memory for that now.");
        }
    }
}
