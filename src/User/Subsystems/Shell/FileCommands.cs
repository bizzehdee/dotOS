#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using DotKernel.Abi;
using DotKernel.Interfaces;

namespace DotKernel.ShellSubsystem
{
    /// <summary>
    /// The shell's commands for files (#174). A path begins at <c>/</c>, and is in double quotes when it has spaces. FileSystem says what the shell
    /// may change. What a command changed is on the disk before it says so. Tested on the host.
    /// </summary>
    internal sealed class FileCommands
    {
        private const int PieceBytes = 64 * 1024;

        // A longer line of a file is shown as several.
        private const int LineCharacters = 200;
        private const int SizeWidth = 12;

        // The program that fetches (#93), and where it keeps what it was told to save.
        private const string Fetcher = "fetch";
        private const string Fetched = "/Data/fetch/fetched";

        private readonly OpenedDirectory _files;
        private readonly Action<string> _writeLine;
        private readonly Func<string, string, bool> _run;

        /// <param name="files">The directory <c>/</c>.</param>
        /// <param name="run">Runs a program with arguments to its end; whether it did what it should. If not, somebody has said why.</param>
        /// <param name="writeLine">Shows a line.</param>
        public FileCommands(OpenedDirectory files, Func<string, string, bool> run, Action<string> writeLine)
        {
            _run = run;
            _files = files;
            _writeLine = writeLine;
        }

        /// <summary>Runs <paramref name="line"/> when it is one of these; false when it is not.</summary>
        public bool Run(string line)
        {
            var at = 0;
            if (!Next(line, ref at, out var command))
                return false;
            string usage;
            var names = 1;
            switch (command)
            {
                case "ls":
                    usage = "ls [directory]";
                    break;
                case "cat":
                    usage = "cat <file>";
                    break;
                case "cp":
                    usage = "cp <file> <new file or directory>";
                    names = 2;
                    break;
                case "mv":
                    usage = "mv <file or directory> <new name or directory>";
                    names = 2;
                    break;
                case "rm":
                    usage = "rm <file or empty directory>";
                    break;
                case "mkdir":
                    usage = "mkdir <directory>";
                    break;
                case "append":
                    usage = "append <file> <text>";
                    break;
                case "fetch":
                    usage = "fetch <address> [file or directory]";
                    names = 2;
                    break;
                default:
                    return false;
            }

            var paths = new List<string>();
            var isWhole = true;
            while (isWhole && paths.Count < names && (isWhole = Next(line, ref at, out var word)) && word.Length != 0)
                paths.Add(word);
            var rest = isWhole ? line.Substring(at).Trim() : string.Empty;
            if (command == "ls" && isWhole && paths.Count == 0)
                paths.Add("/");
            if (command == "fetch" && isWhole && paths.Count == 1)
                names = 1;
            if (!isWhole || paths.Count != names || (rest.Length != 0) != (command == "append"))
            {
                _writeLine("usage: " + usage + "; a name with spaces goes in \"quotes\"");
                return true;
            }

            switch (command)
            {
                case "ls":
                    List(paths[0]);
                    break;
                case "cat":
                    Show(paths[0]);
                    break;
                case "cp":
                    Copy(paths[0], paths[1]);
                    break;
                case "mv":
                    Move(paths[0], paths[1]);
                    break;
                case "rm":
                    Finish("removed ", paths[0], _files.Remove(paths[0]));
                    break;
                case "fetch":
                    Fetch(paths[0], names == 2 ? paths[1] : string.Empty);
                    break;
                case "mkdir":
                    Finish("made ", paths[0], _files.MakeDirectory(paths[0]));
                    break;
                default:
                    Append(paths[0], rest);
                    break;
            }

            return true;
        }

        // The next word, or what is between quotes; empty at the end of the line. False when a quote is not closed.
        private static bool Next(string line, ref int at, out string word)
        {
            while (at < line.Length && (line[at] == ' ' || line[at] == '\t'))
                at++;
            var isQuoted = at < line.Length && line[at] == '"';
            at += isQuoted ? 1 : 0;
            var start = at;
            while (at < line.Length && (isQuoted ? line[at] != '"' : line[at] != ' ' && line[at] != '\t'))
                at++;
            word = line.Substring(start, at - start);
            if (!isQuoted)
                return true;
            var isClosed = at < line.Length;
            at += isClosed ? 1 : 0;
            return isClosed && word.Length != 0;
        }

        private void List(string path)
        {
            var status = _files.Stat(path, out var found);
            if (status != Status.Ok)
            {
                Failed(path, status);
                return;
            }

            if (!found.IsDirectory)
            {
                ShowEntry(found, NameIn(path));
                return;
            }

            status = _files.OpenDirectory(path, FileRights.Read, out var directory);
            if (status != Status.Ok)
            {
                Failed(path, status);
                return;
            }

            ulong position = 0;
            while ((status = directory.Next(ref position, out var entry)) == Status.Ok)
                ShowEntry(entry, entry.Name);
            directory.Close();
            if (status != Status.NotFound)
                Failed(path, status);
        }

        private void ShowEntry(FileEntry entry, string name)
        {
            var time = entry.Modified == 0 ? "-" : UtcText.Format(entry.Modified);
            var size = entry.IsDirectory ? "-" : entry.Length.ToString();
            _writeLine(Pad(time.Length, UtcText.Length) + time + Pad(size.Length, SizeWidth) + size + "  " + name + (entry.IsDirectory ? "/" : string.Empty));
        }

        private static string Pad(int length, int width) => length < width ? new string(' ', width - length) : string.Empty;

        // Nothing in a file may do anything to the terminal.
        private void Show(string path)
        {
            var status = _files.OpenFile(path, FileRights.Read, FileCreation.Never, out var file);
            if (status != Status.Ok)
            {
                Failed(path, status);
                return;
            }

            var bytes = new byte[4096];
            var line = new StringBuilder();
            int read;
            while ((status = file.Read(bytes, out read)) == Status.Ok && read != 0)
            {
                for (var i = 0; i < read; i++)
                {
                    var c = (char)bytes[i];
                    if (c != '\n' && c != '\r')
                        line.Append(c is '\t' or (>= ' ' and <= '~') ? c : '?');
                    if (c != '\n' && line.Length < LineCharacters)
                        continue;
                    _writeLine(line.ToString());
                    line.Clear();
                }
            }

            file.Close();
            if (line.Length != 0)
                _writeLine(line.ToString());
            if (status != Status.Ok)
                Failed(path, status);
        }

        private void Copy(string path, string to)
        {
            to = Target(path, to);
            if (CopyFile(path, to))
                _writeLine("copied " + path + " to " + to);
        }

        // All of it and on the disk, or none; false when it said why not.
        private bool CopyFile(string path, string to)
        {
            var status = _files.OpenFile(path, FileRights.Read, FileCreation.Never, out var from);
            if (status != Status.Ok)
            {
                if (status == Status.WrongType)
                    _writeLine(path + " is a directory; only files are copied");
                else
                    Failed(path, status);
                return false;
            }

            status = _files.OpenFile(to, FileRights.Write, FileCreation.Always, out var into);
            if (status != Status.Ok)
            {
                from.Close();
                Failed(to, status);
                return false;
            }

            var failed = path;
            var bytes = new byte[PieceBytes];
            int read;
            while ((status = from.Read(bytes, out read)) == Status.Ok && read != 0)
            {
                status = into.Write(bytes.AsSpan(0, read));
                if (status == Status.Ok)
                    continue;
                failed = to;
                break;
            }

            if (status == Status.Ok)
            {
                failed = to;
                status = into.Flush();
            }

            from.Close();
            into.Close();
            if (status == Status.Ok)
                return true;
            Failed(failed, status);
            if (_files.Remove(to) != Status.Ok)
                _writeLine("a part of the copy may be left in " + to);
            return false;
        }

        private void Move(string path, string to)
        {
            to = Target(path, to);
            var status = _files.Rename(path, to);
            if (status != Status.InvalidArgument || VolumeOf(path) == VolumeOf(to))
            {
                if (status == Status.NotFound && _files.Stat(path, out _) == Status.Ok)
                    Failed(to, status);
                else
                    Finish("moved ", path, status, to);
                return;
            }

            // Between volumes.
            if (_files.Stat(path, out var entry) == Status.Ok && entry.IsDirectory)
            {
                _writeLine(path + " is a directory; only files are moved to another volume");
                return;
            }

            if (!CopyFile(path, to))
                return;
            status = _files.Remove(path);
            if (status == Status.Ok)
            {
                Finish("moved ", path, status, to);
                return;
            }

            Failed(path, status);
            _writeLine(_files.Remove(to) == Status.Ok ? "it was not moved" : "it is in both places now");
        }

        // The program that talks to the server may write only into its own directory. What it brought is moved from there.
        private void Fetch(string address, string to)
        {
            if (address.IndexOf(' ') >= 0)
            {
                _writeLine("an address has no spaces");
                return;
            }

            if (!_run(Fetcher, to.Length == 0 ? address : address + " save") || to.Length == 0)
                return;
            to = Target(NameOf(address), to);
            var status = Status.Ok;
            var isThere = VolumeOf(to).Length == 0 ? (status = _files.Rename(Fetched, to)) == Status.Ok && (status = Flush(to)) == Status.Ok : CopyFile(Fetched, to);
            if (isThere)
                _writeLine("saved " + to);
            else if (status != Status.Ok)
                Failed(to, status);
            _files.Remove(Fetched);
        }

        // The last part of the path in an address, without what is asked; "fetched" when it has none.
        private static string NameOf(string address)
        {
            var end = 0;
            while (end < address.Length && address[end] is not ('?' or '#'))
                end++;
            var start = end;
            while (start > 0 && address[start - 1] != '/')
                start--;
            return start < end && start > "https://".Length ? address.Substring(start, end - start) : "fetched";
        }

        private void Append(string path, string text)
        {
            var bytes = new byte[text.Length + 1];
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] > '~')
                {
                    _writeLine("only ASCII text can be appended");
                    return;
                }

                bytes[i] = (byte)text[i];
            }

            bytes[text.Length] = (byte)'\n';
            var status = _files.OpenFile(path, FileRights.Write, FileCreation.IfMissing, out var file);
            if (status == Status.Ok)
            {
                status = file.Append(bytes);
                file.Close();
            }

            Finish("appended to ", path, status);
        }

        // In a directory it keeps its name.
        private string Target(string path, string to)
        {
            if (_files.Stat(to, out var entry) != Status.Ok || !entry.IsDirectory)
                return to;
            return (to[to.Length - 1] == '/' ? to : to + "/") + NameIn(path);
        }

        private void Finish(string done, string path, Status status, string to = "")
        {
            if (status == Status.Ok)
                status = Flush(path);
            if (status == Status.Ok)
                _writeLine(done + path + (to.Length == 0 ? string.Empty : " to " + to));
            else
                Failed(path, status);
        }

        // The volume that has the directory which the path is in.
        private Status Flush(string path)
        {
            var end = path.Length;
            while (end > 0 && path[end - 1] == '/')
                end--;
            while (end > 0 && path[end - 1] != '/')
                end--;
            // For / it is every volume.
            var status = _files.OpenDirectory(path.Substring(0, end), FileRights.Read, out var directory);
            if (status != Status.Ok)
                return status;
            status = directory.Flush();
            directory.Close();
            return status;
        }

        private static string NameIn(string path)
        {
            var end = path.Length;
            while (end > 0 && path[end - 1] == '/')
                end--;
            var start = end;
            while (start > 0 && path[start - 1] != '/')
                start--;
            return path.Substring(start, end - start);
        }

        // Which volume a path is on: the name after /Volumes in small letters, or none for the system's.
        private static string VolumeOf(string path)
        {
            var at = 0;
            return NextName(path, ref at) == "volumes" ? NextName(path, ref at) : string.Empty;
        }

        private static string NextName(string path, ref int at)
        {
            while (at < path.Length)
            {
                var name = new StringBuilder();
                for (; at < path.Length && path[at] != '/'; at++)
                    name.Append(path[at] is >= 'A' and <= 'Z' ? (char)(path[at] + ('a' - 'A')) : path[at]);
                at++;
                var text = name.ToString();
                if (text.Length != 0 && text != ".")
                    return text;
            }

            return string.Empty;
        }

        private void Failed(string path, Status status) => _writeLine(status switch
        {
            Status.NotFound => "there is no " + path,
            Status.AlreadyExists => path + " is there already",
            Status.MissingRights => path + " may not be changed: only Package changes /System and /Apps, and a disk can be read-only",
            Status.WrongType => path + " is not the right kind: a file where a directory is needed, or the other way round",
            Status.NotEmpty => path + " is not empty",
            Status.NoSpace => "the disk is full: " + path,
            Status.InvalidArgument => path + " cannot be used: a path has no .. and none of the characters that its disk does not allow",
            Status.DeviceRemoved => "the disk is gone: " + path,
            _ => path + " failed: status " + ((ulong)status).ToString(),
        });
    }
}
