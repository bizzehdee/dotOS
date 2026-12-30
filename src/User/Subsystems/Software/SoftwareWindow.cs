#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.SoftwareSubsystem
{
    /// <summary>The window of Software (#98). What takes long runs beside it, one thing at a time, and what that gave is shown with <see cref="Finish"/>. Tested on the host.</summary>
    internal sealed class SoftwareWindow
    {
        private const int Width = 620;
        private const int Height = 400;

        private readonly Catalogue _catalogue;
        private readonly Action<Func<string>> _start;
        private readonly GuiWindow _window;
        private readonly ListBox _list = new ListBox(12);
        private readonly Button _install = new Button("Install");
        private readonly Button _back = new Button("Go back");
        private readonly Button _remove = new Button("Remove…");
        private readonly ListBox _addresses = new ListBox(8);
        private readonly TextBox _address = new TextBox(40) { MaxLength = 200 };
        private readonly Label _question = new Label(string.Empty) { Wraps = true };
        private readonly Label _message = new Label(" ") { Wraps = true };
        private readonly Widget _main;                      // of these three one is seen
        private readonly Widget _repositories;
        private readonly Widget _removal;
        private List<Entry> _shown = new List<Entry>();
        private Entry? _removing;
        private bool _isBusy;

        private SoftwareWindow(GuiWindow window, Catalogue catalogue, Action<Func<string>> start)
        {
            _window = window;
            _catalogue = catalogue;
            _start = start;
            _install.Clicked = () => With(entry => Run("Getting " + entry.Name + "…", () => _catalogue.Install(entry)));
            _back.Clicked = () => With(entry => Run("Going back…", () => _catalogue.Rollback(entry)));
            _remove.Clicked = () => With(AskToRemove);
            _list.SelectionChanged = ShowChoice;
            _main = Stack.Down().Add(new Label("Apps")).Add(_list, fills: true).Add(Stack.Across().Add(_install).Add(_back).Add(_remove))
                .Add(Stack.Across().Add(new Button("Look for updates", () => Run("Asking the repositories…", _catalogue.Look))).Add(new Button("Repositories…", ShowRepositories)));

            _address.Submitted = Add;
            _repositories = Stack.Down().Add(new Label("Repositories")).Add(_addresses, fills: true).Add(Stack.Across().Add(_address, fills: true).Add(new Button("Add", Add)))
                .Add(Stack.Across().Add(new Button("Remove", RemoveAddress)).Add(new Button("Back to the apps", ShowMain)));

            _removal = Stack.Down().Add(_question)
                .Add(Stack.Across().Add(new Button("Keep the app", ShowMain)).Add(new Button("Remove, but not its data", () => Remove(false))).Add(new Button("Remove with its data", () => Remove(true))));

            var all = Stack.Down().Add(_main, fills: true).Add(_repositories, fills: true).Add(_removal, fills: true).Add(_message);
            all.Padding = -1;
            window.Content = all;
            ShowMain();
            ShowChoice();
        }

        public bool IsClosed => _window.IsClosed;

        /// <summary>What is written below everything.</summary>
        public string Message => _message.Text;

        /// <param name="start">Runs something beside this, and has <see cref="Finish"/> called with what it gave.</param>
        /// <param name="changed">As for <see cref="GuiWindow.Open"/>.</param>
        public static Status Open(Catalogue catalogue, Action<Func<string>> start, Theme? theme, Notification changed, out SoftwareWindow? software)
        {
            software = null;
            var status = GuiWindow.Open("Apps and updates", Width, Height, out var window, theme, WindowKind.Resizable, changed);
            if (status != Status.Ok)
                return status;
            software = new SoftwareWindow(window, catalogue, start);
            software.Run("Reading what is installed…", catalogue.Refresh);
            return Status.Ok;
        }

        public Status Update() => _window.Update();

        public void End() => _window.End();

        /// <summary>What ran has ended.</summary>
        public void Finish(string message)
        {
            _isBusy = false;
            _message.Text = message.Length != 0 ? message : _catalogue.Entries.Count == 0 ? "No app is installed yet. Look for updates to see what the repositories have." : " ";
            // The same one stays chosen, wherever it is now.
            var chosen = Selected;
            var lines = new List<string>();
            var at = -1;
            _shown = _catalogue.Entries;
            foreach (var entry in _shown)
            {
                if (chosen != null && entry.Name == chosen.Name && entry.IsDriver == chosen.IsDriver)
                    at = lines.Count;
                lines.Add(entry.Line);
            }

            _list.Set(lines);
            _list.SelectedIndex = at < 0 && lines.Count != 0 ? 0 : at;
            _addresses.Set(_catalogue.Addresses);
            ShowChoice();
        }

        private Entry? Selected => _list.SelectedIndex < 0 || _list.SelectedIndex >= _shown.Count ? null : _shown[_list.SelectedIndex];

        // Only what can be done with the one that is chosen.
        private void ShowChoice()
        {
            var entry = Selected;
            _install.IsVisible = entry != null && entry.Available.Length != 0;
            _install.Text = entry == null || entry.Installed.Length == 0 ? "Install" : "Update to " + entry.Available;
            _back.IsVisible = entry != null && entry.Previous.Length != 0;
            _back.Text = "Go back to " + (entry?.Previous ?? string.Empty);
            _remove.IsVisible = entry != null && entry.Installed.Length != 0 && !entry.IsDriver;
        }

        private void ShowMain() => Show(_main);

        private void ShowRepositories() => Show(_repositories);

        private void Show(Widget page)
        {
            _main.IsVisible = page == _main;
            _repositories.IsVisible = page == _repositories;
            _removal.IsVisible = page == _removal;
        }

        private void AskToRemove(Entry entry)
        {
            _removing = entry;
            _question.Text = "Remove " + entry.Name + " " + entry.Installed + "? What it has kept is in /Data/" + entry.Name + ", and gone for good when it is removed too.";
            Show(_removal);
        }

        private void Remove(bool withData)
        {
            var entry = _removing!;
            ShowMain();
            Run("Removing " + entry.Name + "…", () => _catalogue.Remove(entry, withData));
        }

        private void Add()
        {
            var address = _address.Text;
            if (address.Length == 0 || _isBusy)
                return;
            _address.Text = string.Empty;
            Run("Adding it…", () => _catalogue.AddRepository(address));
        }

        private void RemoveAddress()
        {
            var address = _addresses.Selected;
            if (address != null)
                Run("Removing it…", () => _catalogue.RemoveRepository(address));
        }

        private void With(Action<Entry> what)
        {
            if (Selected is { } entry && !_isBusy)
                what(entry);
        }

        private void Run(string says, Func<string> what)
        {
            if (_isBusy)
                return;
            _isBusy = true;
            _message.Text = says;
            _start(what);
        }
    }
}
