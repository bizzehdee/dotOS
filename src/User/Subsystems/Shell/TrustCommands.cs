#nullable enable
using System;
using System.Text;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;

namespace DotOS.ShellSubsystem
{
    /// <summary>The shell's <c>trust</c> (#93): whose certificates apps believe when they connect to a server. Tested on the host.</summary>
    internal sealed class TrustCommands
    {
        private const uint MaxListed = 4096;
        private const int ShownDigits = 16;
        private const string Usage = "usage: trust list | trust add <file> | trust remove|restore <the start of its number in trust list>";

        private readonly IPackages _packages;
        private readonly FileOpener _open;
        private readonly Action<Endpoint> _close;
        private readonly Action<string> _writeLine;

        /// <param name="close">Ends a file's session.</param>
        public TrustCommands(IPackages packages, FileOpener open, Action<Endpoint> close, Action<string> writeLine)
        {
            _packages = packages;
            _open = open;
            _close = close;
            _writeLine = writeLine;
        }

        public void Run(string[] words)
        {
            if (words.Length == 2 && words[1] == "list")
                List();
            else if (words.Length >= 3 && words[1] == "add")
                Add(PackageCommands.Rest(words));
            else if (words.Length == 3 && (words[1] is "remove" or "restore"))
                Set(words[2], words[1] == "restore");
            else
                _writeLine(Usage);
        }

        private void List()
        {
            for (uint i = 0; i < MaxListed; i++)
            {
                var status = _packages.RootAt(i, out var name, out var fingerprint, out var isAdded, out var isTrusted);
                if (status == Status.NotFound)
                    return;
                if (status != Status.Ok)
                {
                    _writeLine(Failed(status));
                    return;
                }

                _writeLine(fingerprint.Substring(0, Math.Min(ShownDigits, fingerprint.Length)) + "  " + name + (isAdded ? " (added)" : isTrusted ? string.Empty : " (removed)"));
            }
        }

        private void Add(string path)
        {
            var status = _open(path, out var file);
            if (status != Status.Ok)
            {
                _writeLine(status == Status.NotFound ? "there is no " + path : "opening " + path + " failed: status " + ((ulong)status).ToString());
                return;
            }

            status = _packages.AddRoot(file, out var name, out var problem);
            _close(file);
            _writeLine(status == Status.Ok ? "apps believe " + name + " from now on" : path + " was not added: " + problem);
        }

        private void Set(string typed, bool isTrusted)
        {
            // Others write it with colons and in capitals.
            var fingerprint = new StringBuilder();
            foreach (var each in typed.AsSpan())
            {
                if (each != ':')
                    fingerprint.Append(each is >= 'A' and <= 'F' ? (char)(each + 32) : each);
            }

            var status = _packages.SetRootTrusted(fingerprint.ToString(), isTrusted, out var name);
            _writeLine(status switch
            {
                Status.Ok => "apps " + (isTrusted ? "believe " : "no longer believe ") + name + ", from the next connection on",
                Status.AlreadyExists => name + (isTrusted ? " is trusted already" : " is removed already"),
                Status.NotFound => "no authority, or more than one, has a number that begins so; type 8 digits at the least",
                _ => Failed(status),
            });
        }

        private static string Failed(Status status) => status switch
        {
            Status.WouldBlock => "try again: the system disk has just come",
            Status.DeviceError => "what was changed before cannot be read from the system disk, so nobody is trusted now",
            _ => "it failed: status " + ((ulong)status).ToString(),
        };
    }
}
