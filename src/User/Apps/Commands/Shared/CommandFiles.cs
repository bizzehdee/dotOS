#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.ShellCommands
{
    /// <summary>What a command for files works on (#228): the names that somebody typed at the shell, and nothing else.</summary>
    internal sealed class CommandFiles
    {
        public const string First = IFileSystem.FirstName;
        public const string Second = IFileSystem.SecondName;

        private readonly Action<string> _writeLine;

        /// <param name="names">A session of <see cref="IFileSystem.OpenNames"/>.</param>
        /// <param name="text">What else was typed.</param>
        public CommandFiles(OpenedDirectory names, string text, Action<string> writeLine)
        {
            Names = names;
            Text = text;
            _writeLine = writeLine;
            names.NamedPath(First, out var path);
            names.NamedPath(Second, out var to);
            Path = path;
            To = to;
        }

        public OpenedDirectory Names { get; }

        /// <summary>What was typed for <see cref="First"/>.</summary>
        public string Path { get; }

        /// <summary>For <see cref="Second"/>; empty when there is none.</summary>
        public string To { get; }

        public string Text { get; }

        public void WriteLine(string line) => _writeLine(line);

        /// <returns>False, for the command to return.</returns>
        public bool Fail(string path, Status status)
        {
            _writeLine(FileCopy.Describe(path, status));
            return false;
        }

        /// <summary>After a change: says that it is done once it is on the disk.</summary>
        public bool Finish(string done, Status status)
        {
            if (status == Status.Ok)
                status = Names.Flush();
            if (status != Status.Ok)
                return Fail(Path, status);
            _writeLine(done + Path + (To.Length == 0 ? string.Empty : " to " + To));
            return true;
        }
    }
}
