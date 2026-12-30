#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.ShellSubsystem
{
    /// <param name="text">What else was typed.</param>
    /// <param name="names">A session of <see cref="IFileSystem.OpenNames"/>.</param>
    internal delegate void CommandStarter(string program, string text, OpenedDirectory names);

    /// <summary>
    /// The shell's commands for files (#174). A path begins at <c>/</c>, and is in double quotes when it has spaces. Each is a program of its own (#228), which can reach the
    /// names that were typed and nothing else; FileSystem says what may be changed there. Tested on the host.
    /// </summary>
    internal sealed class FileCommands
    {
        // The program that fetches (#93), and where it keeps what it was told to save.
        public const string Fetcher = "fetch";
        public const string Fetched = "/Data/fetch/fetched";

        private readonly OpenedDirectory _files;
        private readonly Action<string> _writeLine;
        private readonly Func<string, string, bool> _run;
        private readonly CommandStarter _command;

        /// <param name="files">The directory <c>/</c>.</param>
        /// <param name="run">Runs a program with arguments to its end; whether it did what it should. If not, somebody has said why.</param>
        /// <param name="command">Runs one of the system's own programs on names that it takes over, to its end.</param>
        /// <param name="writeLine">Shows a line.</param>
        public FileCommands(OpenedDirectory files, Func<string, string, bool> run, CommandStarter command, Action<string> writeLine)
        {
            _command = command;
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
                    Start(command, FileRights.List, paths[0]);
                    break;
                case "cat":
                    Start(command, FileRights.Read, paths[0]);
                    break;
                case "cp":
                    Start(command, FileRights.Read, paths[0], FileRights.Write, Target(paths[0], paths[1]));
                    break;
                case "mv":
                    Start(command, FileRights.Read | FileRights.Write, paths[0], FileRights.Write, Target(paths[0], paths[1]));
                    break;
                case "fetch":
                    Fetch(paths[0], names == 2 ? paths[1] : string.Empty);
                    break;
                default:
                    Start(command, FileRights.Write, paths[0], text: rest);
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

        // The program gets what the arguments name, whether that is there or not, and says itself what came of it.
        private void Start(string command, FileRights rights, string path, FileRights newRights = FileRights.None, string to = "", string text = "")
        {
            var status = _files.OpenNames(path, rights, to, newRights, out var names);
            if (status == Status.Ok)
                _command(command, text, names);
            else
                _writeLine(FileCopy.Describe(path, status));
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
            var isThere = FilePath.VolumeOf(to).Length == 0 ? (status = _files.Rename(Fetched, to)) == Status.Ok && (status = Flush(to)) == Status.Ok : FileCopy.Run(_files, Fetched, to, Fetched, to, _writeLine);
            if (isThere)
                _writeLine("saved " + to);
            else if (status != Status.Ok)
                _writeLine(FileCopy.Describe(to, status));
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

        // In a directory it keeps its name.
        private string Target(string path, string to)
        {
            if (_files.Stat(to, out var entry) != Status.Ok || !entry.IsDirectory)
                return to;
            return (to[to.Length - 1] == '/' ? to : to + "/") + FilePath.NameIn(path);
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
    }
}
