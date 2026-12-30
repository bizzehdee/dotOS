using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Api;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.User.Runtime;

namespace DotOS.Tests.GuiApp
{
    /// <summary>
    /// A list of notes with widgets (#96): what is typed is added, saved to a file of the app's that the dialog asks for, and read from one. It says in the log what it did. With
    /// "poor" it takes all of its memory first and asks for a font then.
    /// </summary>
    public static class Program
    {
        private const int Width = 420;
        private const int Height = 320;

        private static GuiWindow s_window;
        private static ListBox s_notes;
        private static TextBox s_text;
        private static Label s_message;
        private static OpenedDirectory s_files;

        public static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "poor")
                return StaysPoor() ? 0 : 1;
            var status = NativeApi.Data(out s_files);
            if (status == Status.Ok)
                status = GuiWindow.Open("Notes", Width, Height, out s_window);
            if (status != Status.Ok)
            {
                Debug.Print("has no window: " + ((ulong)status).ToString());
                return 1;
            }

            s_notes = new ListBox();
            s_text = new TextBox { Submitted = Add };
            s_message = new Label("Type a note");
            var isDark = false;
            var menus = new MenuBar(
                new Menu("File", new MenuItem("Open…", () => FileDialog.Open(s_window.Surface, s_files, Open), KeyCode.O),
                    new MenuItem("Save as…", () => FileDialog.Save(s_window.Surface, s_files, "notes.txt", Save), KeyCode.S), new MenuItem("Quit", s_window.Close, KeyCode.Q)),
                new Menu("Elsewhere", new MenuItem("Open…", () => Ask(PickKind.Read, string.Empty, OpenPicked), KeyCode.E),
                    new MenuItem("Save as…", () => Ask(PickKind.Save, "notes.txt", SavePicked), KeyCode.R)),
                new Menu("View", new MenuItem("Light or dark", () =>
                {
                    isDark = !isDark;
                    var theme = s_window.Surface.Theme;
                    s_window.Surface.Theme = isDark ? Theme.Dark(theme.Text, theme.Code) : Theme.Light(theme.Text, theme.Code);
                }, KeyCode.D)));
            var typed = Stack.Across().Add(s_text, fills: true).Add(new Button("Add", Add));
            var body = Stack.Down().Add(typed).Add(s_notes, fills: true).Add(s_message);
            body.Padding = -1;
            var all = Stack.Down().Add(menus).Add(body, fills: true);
            all.Spacing = 0;
            s_window.Content = all;
            s_window.Surface.Focus(s_text);
            s_window.Show();
            Debug.Print("is open");
            status = App.Run();
            Debug.Print("closed: " + ((ulong)status).ToString());
            return status == Status.Ok ? 0 : 1;
        }

        private static void Add()
        {
            if (s_text.Text.Length == 0)
                return;
            s_notes.Add(s_text.Text);
            Say("added " + s_text.Text);
            s_text.Text = string.Empty;
            s_window.Surface.Focus(s_text);
        }

        // By the system's dialog (#186), which gives a file that this app could not reach.
        private static void Ask(PickKind kind, string name, Action<OpenedFile, string> picked)
        {
            var status = s_window.PickFile(kind, name, picked);
            Say(status == Status.Ok ? "asks for a file" : "cannot ask for a file: " + ((ulong)status).ToString());
        }

        private static void SavePicked(OpenedFile file, string name)
        {
            if (file == null)
            {
                Say("nothing was picked");
                return;
            }

            var status = Write(file);
            Say(status == Status.Ok ? "saved " + name + " elsewhere" : "not saved: " + ((ulong)status).ToString());
        }

        private static void OpenPicked(OpenedFile file, string name)
        {
            if (file == null)
            {
                Say("nothing was picked");
                return;
            }

            // It was asked for to read, and the rest of the disk is not there.
            var written = file.Write(new byte[1]);
            var listed = new OpenedDirectory(file.Session).OpenFile("notes.txt", FileRights.Read, FileCreation.Never, out _);
            var status = Read(file);
            Say(status == Status.Ok ? "opened " + name + " elsewhere with " + s_notes.Count.ToString() + ", writing gives " + ((ulong)written).ToString() + ", others "
                + ((ulong)listed).ToString() : "not opened: " + ((ulong)status).ToString());
        }

        private static void Save(string path)
        {
            var status = s_files.OpenFile(path, FileRights.Read | FileRights.Write, FileCreation.IfMissing, out var file);
            if (status == Status.Ok)
                status = Write(file);
            Say(status == Status.Ok ? "saved " + path : "not saved: " + ((ulong)status).ToString());
        }

        private static Status Write(OpenedFile file)
        {
            var bytes = new List<byte>();
            for (var i = 0; i < s_notes.Count; i++)
            {
                foreach (var letter in s_notes[i].AsSpan())
                    bytes.Add((byte)letter);
                bytes.Add((byte)'\n');
            }

            var status = file.SetLength(0);
            if (status == Status.Ok)
                status = file.Write(bytes.ToArray());
            file.Close();
            return status;
        }

        private static void Open(string path)
        {
            var status = s_files.OpenFile(path, FileRights.Read, FileCreation.Never, out var file);
            if (status == Status.Ok)
                status = Read(file);
            Say(status == Status.Ok ? "opened " + path + " with " + s_notes.Count.ToString() : "not opened: " + ((ulong)status).ToString());
        }

        private static Status Read(OpenedFile file)
        {
            var bytes = new byte[4096];
            var status = file.Read(bytes, out var length);
            file.Close();
            var text = new char[length];
            for (var i = 0; i < length; i++)
                text[i] = (char)bytes[i];
            s_notes.Set(new string(text).TrimEnd('\n').Split('\n'));
            return status;
        }

        private static void Say(string message)
        {
            s_message.Text = message;
            Debug.Print(message);
        }

        // What it cannot pay for it does not get, and later it does.
        private static bool StaysPoor()
        {
            var taken = new List<PageBuffer>();
            while (PageBuffer.Allocate(16, out _) is { } buffer)
                taken.Add(buffer);
            var refused = NativeApi.Font(FontKind.Sans, out _);
            foreach (var buffer in taken)
                buffer.Close();
            var given = NativeApi.Font(FontKind.Sans, out var file);
            Debug.Print("without memory it got " + ((ulong)refused).ToString() + ", with it " + ((ulong)given).ToString());
            return refused == Status.QuotaExceeded && given == Status.Ok && file.Length > 100_000;
        }
    }
}
