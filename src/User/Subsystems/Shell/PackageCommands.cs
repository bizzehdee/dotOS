#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;

namespace DotOS.ShellSubsystem
{
    /// <summary>
    /// The shell's <c>pkg</c> and <c>run</c> (#78). Package never gets a path: the shell opens the file, which it may only read, and passes that on.
    /// Tested on the host.
    /// </summary>
    internal sealed class PackageCommands
    {
        private const uint MaxListed = 1024;
        private const string Usage = "usage: pkg list | pkg available | pkg update | pkg install <file or name> | pkg rollback|uninstall <app> | pkg repo list|add|remove | pkg system [rollback]";
        private const string NotHere = "this machine does not start from the system volume, so no system can be installed there";
        private const string FirstSystem = "the one that the disk was written with";

        private readonly IPackages _packages;
        private readonly FileOpener _open;
        private readonly Action<Endpoint> _close;
        private readonly Func<string, string, Status> _start;
        private readonly RepositoryCommands _repositories;
        private readonly Action<string> _writeLine;
        private string? _uninstalling;              // the app whose data is being asked about

        /// <param name="close">Ends a file's session.</param>
        /// <param name="start">Starts an app with arguments, and says later how it ended.</param>
        public PackageCommands(IPackages packages, FileOpener open, Action<Endpoint> close, Func<string, string, Status> start, RepositoryCommands repositories, Action<string> writeLine)
        {
            _repositories = repositories;
            _packages = packages;
            _open = open;
            _close = close;
            _start = start;
            _writeLine = writeLine;
        }

        /// <summary>Takes <paramref name="line"/> as the answer to a question; false when none was asked.</summary>
        public bool Answer(string line)
        {
            var app = _uninstalling;
            _uninstalling = null;
            if (app == null)
                return false;
            var answer = line.Trim();
            if (answer is "yes" or "no")
                Uninstall(app, answer == "yes");
            else
                _writeLine(app + " stays installed");
            return true;
        }

        public void Run(string[] words)
        {
            if (words.Length == 2 && words[1] == "list")
                List();
            else if (words.Length >= 2 && words[1] == "repo")
                _repositories.Run(words);
            else if (words.Length == 2 && words[1] == "available")
                _repositories.ShowAvailable();
            else if (words.Length == 2 && words[1] == "update")
                _repositories.Update();
            else if (words.Length == 3 && words[1] == "install" && words[2][0] != '/')
                _repositories.Install(words[2]);
            else if (words.Length >= 3 && words[1] == "install")
                Install(Rest(words));
            else if (words.Length == 3 && words[1] == "rollback")
                Rollback(words[2]);
            else if (words.Length == 2 && words[1] == "system")
                ShowSystem();
            else if (words.Length == 3 && words[1] == "system" && words[2] == "rollback")
                RollbackSystem();
            else if (words.Length == 3 && words[1] == "uninstall")
                Ask(words[2]);
            else
                _writeLine(Usage);
        }

        /// <summary>For a line that begins with no command: the app of that name, if there is one (#228).</summary>
        public void StartNamed(string[] words)
        {
            var status = _start(words[0], Rest(words, 1));
            // A program of the system that is no app gives the other.
            if (status is Status.NotFound or Status.InvalidArgument)
                _writeLine(words[0] + ": no such command or app; try help");
            else
                SayStarted(words[0], status);
        }

        public void Start(string[] words)
        {
            if (words.Length < 2)
            {
                _writeLine("usage: run <app> [arguments]");
                return;
            }

            SayStarted(words[1], _start(words[1], Rest(words)));
        }

        private void SayStarted(string name, Status status) => _writeLine(status switch
        {
            Status.Ok => "started " + name,
            Status.NotFound => "no app is called " + name,
            Status.MissingRights => name + " may not run: its signature does not hold, or it asks for more than an app may have",
            Status.QuotaExceeded => Room.NoneFor(name),
            _ => Failed("run", status),
        });

        /// <summary>For <c>pkg install</c> and <c>drv install</c>: Package sees what it is.</summary>
        public void Install(string path)
        {
            var status = _open(path, out var file);
            if (status != Status.Ok)
            {
                _writeLine(status == Status.NotFound ? "there is no " + path : Failed("opening " + path, status));
                return;
            }

            status = _packages.Install(file, out var name, out var version, out var problem);
            _close(file);
            if (status == Status.Ok)
                _writeLine("installed " + name + " " + version);
            else if (problem.Length != 0)
                _writeLine("not installed: " + problem + " (status " + ((ulong)status).ToString() + ")");
            else
                _writeLine(Failed("pkg install", status));
        }

        private void Rollback(string app)
        {
            var status = _packages.Rollback(app, out var version);
            _writeLine(status switch
            {
                Status.Ok => app + " is " + version + " again",
                Status.NotFound => "no version of " + app + " came before this one",
                _ => Failed("pkg rollback", status),
            });
        }

        private void ShowSystem()
        {
            var status = _packages.SystemVersions(out var version, out var hasPrevious, out var previous);
            _writeLine(status switch
            {
                Status.Ok => "the system that starts is " + NameOf(version) + (hasPrevious ? ", and before it was " + NameOf(previous) : string.Empty),
                Status.NotImplemented => NotHere,
                _ => Failed("pkg system", status),
            });
        }

        private void RollbackSystem()
        {
            var status = _packages.RollbackSystem(out var version);
            _writeLine(status switch
            {
                Status.Ok => "after a restart the system is " + NameOf(version) + " again",
                Status.NotFound => "there is no other system to go back to",
                Status.NotImplemented => NotHere,
                _ => Failed("pkg system rollback", status),
            });
        }

        private static string NameOf(string version) => version.Length != 0 ? version : FirstSystem;

        private void Ask(string app)
        {
            for (uint i = 0; i < MaxListed && _packages.At(i, out var name, out _, out _) == Status.Ok; i++)
            {
                if (name != app)
                    continue;
                _uninstalling = app;
                _writeLine("remove what " + app + " has in /Data too? yes, no, or anything else to keep the app");
                return;
            }

            _writeLine("no installed app is called " + app);
        }

        private void Uninstall(string app, bool withData)
        {
            var status = _packages.Uninstall(app, withData);
            _writeLine(status == Status.Ok ? "removed " + app + (withData ? " and its data" : "; its data is still in /Data/" + app) : Failed("pkg uninstall", status));
        }

        private void List()
        {
            for (uint i = 0; i < MaxListed; i++)
            {
                var status = _packages.At(i, out var name, out var version, out var previous);
                if (status == Status.NotFound)
                {
                    if (i == 0)
                        _writeLine("no app is installed");
                    return;
                }

                if (status != Status.Ok)
                {
                    _writeLine(Failed("pkg list", status));
                    return;
                }

                _writeLine(name + " " + version + (previous.Length != 0 ? ", and " + previous + " to roll back to" : string.Empty));
            }
        }

        // The words after the first two or `count`, with one space between each.
        public static string Rest(string[] words, int count = 2)
        {
            var rest = new string[words.Length - count];
            Array.Copy(words, count, rest, 0, rest.Length);
            return string.Join(" ", rest);
        }

        private static string Failed(string command, Status status) => command + " failed: status " + ((ulong)status).ToString();
    }
}
