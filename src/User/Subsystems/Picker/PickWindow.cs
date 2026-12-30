#nullable enable
using System;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.PickerSubsystem
{
    /// <summary>The window for one question (#186): who asks, what they will be able to do, and the files. Tested on the host.</summary>
    internal sealed class PickWindow
    {
        /// <summary>It takes no keys and clicks for so long: what somebody was typing when it came must not pick anything.</summary>
        public const ulong QuietNanoseconds = 700_000_000;

        private const int Width = 500;
        private const int Height = 380;
        private const string First = "Home";
        private const string Volumes = "Volumes";
        private const string ChooseFolder = "Choose a folder first";

        private readonly PickRequest _request;
        private readonly PickRequests _requests;
        private readonly OpenedDirectory _root;
        private readonly GuiWindow _window;
        private readonly Label _label;
        private bool _isAsking;
        private bool _isAnswered;

        private PickWindow(PickRequest request, PickRequests requests, OpenedDirectory root, GuiWindow window)
        {
            _request = request;
            _requests = requests;
            _root = root;
            _window = window;
            _label = new Label(Question) { Wraps = true };
            var all = Stack.Down().Add(_label);
            all.Padding = -1;
            window.Content = all;
            window.Closed += () => Answer(default, string.Empty);
            App.After(QuietNanoseconds, Begin);
        }

        /// <summary>It has gone, and the question was answered.</summary>
        public event Action? Closed;

        /// <summary>It waits for its first moments to pass.</summary>
        public bool IsQuiet => !_isAsking && !_isAnswered;

        private string Question => _request.Kind switch
        {
            PickKind.Read => "Which file may " + _request.AppName + " read?",
            PickKind.Change => "Which file may " + _request.AppName + " read and change?",
            PickKind.Save => "Where may " + _request.AppName + " save this file?",
            _ => "Which folder may " + _request.AppName + " read and change, with all that is in it?",
        };

        /// <param name="root">As FileSystem gives it with <see cref="ServiceRoles.PickedFiles"/>. It stays the caller's.</param>
        public static Status Open(PickRequest request, PickRequests requests, OpenedDirectory root, Theme theme, out PickWindow? opened)
        {
            opened = null;
            var status = GuiWindow.Open(request.AppName + (request.Kind == PickKind.Folder ? " asks for a folder" : " asks for a file"), Width, Height, out var window, theme);
            if (status == Status.Ok)
                opened = new PickWindow(request, requests, root, window);
            return status;
        }

        /// <summary>It goes when the app has ended.</summary>
        public void CloseIfOver()
        {
            if (_requests.IsOver(_request))
                _window.Close();
        }

        private void Begin()
        {
            if (_isAnswered)
                return;
            _isAsking = true;
            _label.Text = string.Empty;             // the dialog says it
            Ask(First, _request.Name, null);
        }

        private void Ask(string directory, string name, string? message) => FileDialog.Ask(_window.Surface, _root, Question, directory, name,
            _request.Kind == PickKind.Save ? FileChoice.Save : _request.Kind == PickKind.Folder ? FileChoice.Folder : FileChoice.Open, Take, () => Answer(default, string.Empty), message);

        private void Take(string path)
        {
            var names = path.Split('/');
            var isFolder = _request.Kind == PickKind.Folder;
            // Neither everything there is nor all volumes at once, and no file beside those.
            var least = (string.Equals(names[0], Volumes, StringComparison.OrdinalIgnoreCase) ? 2 : 1) + (isFolder ? 0 : 1);
            var name = names[names.Length - 1];
            var parent = isFolder ? path : path.Substring(0, Math.Max(0, path.Length - name.Length - 1));
            if (path.Length == 0 || names.Length < least)
            {
                Ask(parent, isFolder ? string.Empty : name, ChooseFolder);
                return;
            }

            var rights = _request.Kind == PickKind.Read ? FileRights.Read : FileRights.Read | FileRights.Write;
            Status status;
            Endpoint session = default;
            if (isFolder)
            {
                status = _root.OpenDirectory(path, rights, out var folder);
                if (status == Status.Ok)
                    session = folder.Session;
            }
            else
            {
                status = _root.OpenFile(path, rights, _request.Kind == PickKind.Save ? FileCreation.IfMissing : FileCreation.Never, out var file);
                if (status == Status.Ok)
                    session = file.Session;
            }

            if (status == Status.Ok)
                Answer(session, name);
            else
                Ask(parent, isFolder ? string.Empty : name, status == Status.MissingRights ? "It can only be read" : status == Status.NotFound ? "It is not there any more" : "It cannot be opened");
        }

        private void Answer(Endpoint session, string name)
        {
            // Once: the window that goes answers too, with nothing.
            if (_isAnswered)
                return;
            _isAnswered = true;
            _requests.Answer(_request, session, name);
            _window.Close();
            Closed?.Invoke();
        }
    }
}
