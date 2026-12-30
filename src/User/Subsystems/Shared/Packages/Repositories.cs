#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Subsystems
{
    /// <summary>Opens a file to read.</summary>
    internal delegate Status FileOpener(string path, out Endpoint file);

    /// <summary>
    /// The repositories (#92), for the shell and for Software (#98). The program <c>fetch</c> gets each file, which goes to Package, and Package says whether it is what it
    /// should be: neither the server nor the program that fetched is trusted. Tested on the host.
    /// </summary>
    internal sealed class Repositories
    {
        private const string IndexFile = "index";
        private const ulong NanosecondsPerSecond = 1_000_000_000;

        private readonly IPackages _packages;
        private readonly ITime _time;
        private readonly Func<string, bool> _fetch;
        private readonly string _fetched;
        private readonly FileOpener _open;
        private readonly Action<Endpoint> _close;
        private readonly Action<string> _remove;
        private readonly Action<string> _say;

        /// <param name="fetch">Runs <c>fetch</c> with these arguments and waits; false when it did not get everything, which it has said itself.</param>
        /// <param name="fetched">Where <c>fetch</c> leaves what it got.</param>
        /// <param name="close">Ends a file's session.</param>
        /// <param name="remove">Removes a file.</param>
        /// <param name="say">Takes what went wrong, for the person.</param>
        public Repositories(IPackages packages, ITime time, Func<string, bool> fetch, string fetched, FileOpener open, Action<Endpoint> close, Action<string> remove, Action<string> say)
        {
            _packages = packages;
            _time = time;
            _fetch = fetch;
            _fetched = fetched;
            _open = open;
            _close = close;
            _remove = remove;
            _say = say;
        }

        /// <summary>
        /// Has Package take each repository's index and calls <paramref name="use"/> with its address and name, until that says false. False when one could not be read,
        /// or there is none.
        /// </summary>
        /// <param name="none">What to say when there is none.</param>
        public bool ForEach(string none, Func<string, string, bool> use)
        {
            var isWhole = true;
            for (uint i = 0; ; i++)
            {
                var status = _packages.RepositoryAt(i, out var address, out _);
                if (status == Status.NotFound && i != 0)
                    return isWhole;
                if (status != Status.Ok)
                {
                    _say(status == Status.NotFound ? none : Failed(status));
                    return false;
                }

                if (!UseIndex(address, out var name))
                    isWhole = false;
                else if (!use(address, name))
                    return isWhole;
            }
        }

        /// <summary>Has Package take the newest index of one of them, which it goes by from then on.</summary>
        public bool UseIndex(string address, out string name)
        {
            var repository = string.Empty;
            var problem = string.Empty;
            // Without a clock Package says that itself.
            var now = _time.UtcNow(out var nanoseconds) == Status.Ok ? nanoseconds / NanosecondsPerSecond : 0;
            var isTaken = Fetch(address + IndexFile, IPackages.MaxIndexBytes, file => _packages.UseIndex(address, file, now, out repository, out problem), out var status);
            name = repository;
            if (!isTaken || status == Status.Ok)
                return isTaken;
            _say(address + " is not used: " + (problem.Length != 0 ? problem : "status " + ((ulong)status).ToString()));
            return false;
        }

        /// <summary>What the index in use has at a place; false past the last.</summary>
        public bool Next(uint index, out OfferedPackage offered)
        {
            var status = _packages.OfferedAt(index, out var isDriver, out var name, out var version, out var file, out var length, out var installed, out var standing);
            offered = new OfferedPackage(isDriver, name, version, file, length, installed, standing);
            if (status is not (Status.Ok or Status.NotFound))
                _say(Failed(status));
            return status == Status.Ok;
        }

        /// <summary>Installs a package of the index in use, which is that of the repository at <paramref name="address"/>.</summary>
        public bool Get(string address, OfferedPackage offered)
        {
            var problem = string.Empty;
            if (!Fetch(address + offered.File, offered.Length, file => _packages.InstallOffered(offered.IsDriver, offered.Name, offered.Version, file, out problem), out var status))
                return false;
            if (status != Status.Ok)
                _say(offered.Name + " " + offered.Version + " was not installed: " + (problem.Length != 0 ? problem : "status " + ((ulong)status).ToString()));
            return status == Status.Ok;
        }

        public static string Failed(Status status) =>
            status == Status.DeviceError ? "the list of repositories cannot be read from the system disk" : "pkg failed: status " + ((ulong)status).ToString();

        // Gets a file of at most so many bytes, and has Package look at it. False when there is no file; that was said then.
        private bool Fetch(string address, ulong most, Func<Endpoint, Status> take, out Status status)
        {
            status = Status.NotFound;
            if (!_fetch(address + " save " + most.ToString()))
                return false;
            status = _open(_fetched, out var file);
            if (status != Status.Ok)
            {
                _say("what was fetched cannot be read: status " + ((ulong)status).ToString());
                return false;
            }

            status = take(file);
            _close(file);
            _remove(_fetched);
            return true;
        }
    }

    /// <summary>A package that a repository has.</summary>
    internal readonly struct OfferedPackage
    {
        public OfferedPackage(bool isDriver, string name, string version, string file, ulong length, string installed, PackageStanding standing)
        {
            IsDriver = isDriver;
            Name = name;
            Version = version;
            File = file;
            Length = length;
            Installed = installed;
            Standing = standing;
        }

        public bool IsDriver { get; }

        public string Name { get; }

        public string Version { get; }

        public string File { get; }

        public ulong Length { get; }

        public string Installed { get; }

        public PackageStanding Standing { get; }
    }
}
