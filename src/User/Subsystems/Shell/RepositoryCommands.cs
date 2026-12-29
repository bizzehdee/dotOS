#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.ShellSubsystem
{
    /// <summary>
    /// The shell's <c>pkg repo</c>, <c>pkg available</c>, <c>pkg update</c> and <c>pkg install</c> by name (#92). The program <c>fetch</c> gets each file, which goes to
    /// Package, and Package says whether it is what it should be: neither the server nor the program that fetched is trusted. Tested on the host.
    /// </summary>
    internal sealed class RepositoryCommands
    {
        private const string IndexFile = "index";
        private const ulong NanosecondsPerSecond = 1_000_000_000;
        private const string Usage = "usage: pkg repo list | pkg repo add|remove <address>";

        private readonly IPackages _packages;
        private readonly ITime _time;
        private readonly Func<string, bool> _fetch;
        private readonly FileOpener _open;
        private readonly Action<Endpoint> _close;
        private readonly Action<string> _remove;
        private readonly Action<string> _writeLine;

        /// <param name="fetch">Runs <c>fetch</c> with these arguments and waits; false when it did not get everything, which it has said itself.</param>
        /// <param name="close">Ends a file's session.</param>
        /// <param name="remove">Removes a file.</param>
        public RepositoryCommands(IPackages packages, ITime time, Func<string, bool> fetch, FileOpener open, Action<Endpoint> close, Action<string> remove, Action<string> writeLine)
        {
            _packages = packages;
            _time = time;
            _fetch = fetch;
            _open = open;
            _close = close;
            _remove = remove;
            _writeLine = writeLine;
        }

        /// <summary><c>pkg repo</c> and what follows it.</summary>
        public void Run(string[] words)
        {
            if (words.Length == 3 && words[2] == "list")
                List();
            else if (words.Length == 4 && words[2] == "add")
                Add(words[3]);
            else if (words.Length == 4 && words[2] == "remove")
                Remove(words[3]);
            else
                _writeLine(Usage);
        }

        /// <summary>What the repositories have.</summary>
        public void ShowAvailable() => ForEach((address, name) =>
        {
            for (uint i = 0; Next(i, out var offered); i++)
            {
                _writeLine(offered.Name + " " + offered.Version + (offered.IsDriver ? ", a driver, in " : ", in ") + name + (offered.Standing switch
                {
                    PackageStanding.New => string.Empty,
                    PackageStanding.PartOfSystem => "; " + offered.Installed + " is part of the system",
                    PackageStanding.Newer => "; " + offered.Installed + " is installed, and pkg update gets this one",
                    _ => "; " + offered.Installed + " is installed",
                }));
            }

            return true;
        });

        /// <summary>Installs what is newer than what is installed.</summary>
        public void Update()
        {
            var updated = 0;
            var failed = 0;
            var isWhole = ForEach((address, name) =>
            {
                for (uint i = 0; Next(i, out var offered); i++)
                {
                    if (offered.Standing != PackageStanding.Newer)
                        continue;
                    if (!Get(address, offered))
                    {
                        failed++;
                        continue;
                    }

                    updated++;
                    _writeLine("updated " + offered.Name + " from " + offered.Installed + " to " + offered.Version
                        + (offered.IsDriver ? "; drv reload " + offered.Name + " puts it to use" : string.Empty));
                }

                return true;
            });
            if (failed != 0)
                _writeLine(failed.ToString() + " could not be updated");
            else if (isWhole && updated == 0)
                _writeLine("everything is up to date");
        }

        /// <summary>Installs an app or a driver from the first repository that has it.</summary>
        public void Install(string wanted)
        {
            var isFound = false;
            var isWhole = ForEach((address, name) =>
            {
                for (uint i = 0; Next(i, out var offered); i++)
                {
                    if (offered.Name != wanted)
                        continue;
                    isFound = true;
                    if (offered.Standing is PackageStanding.New or PackageStanding.Newer)
                    {
                        if (Get(address, offered))
                            _writeLine("installed " + offered.Name + " " + offered.Version + " from " + name);
                    }
                    else
                    {
                        _writeLine(offered.Name + " " + offered.Installed + (offered.Standing == PackageStanding.PartOfSystem ? " is part of the system" : " is installed already"));
                    }

                    return false;
                }

                return true;
            });
            if (isWhole && !isFound)
                _writeLine("no repository has " + wanted + "; a file begins with /, such as /Volumes/<disk>/" + wanted + ".dkpkg");
        }

        // Has Package take each repository's index and calls `use` with its address and name, until that says false. False when one could not be read, or there is none.
        private bool ForEach(Func<string, string, bool> use)
        {
            var isWhole = true;
            for (uint i = 0; ; i++)
            {
                var status = _packages.RepositoryAt(i, out var address, out _);
                if (status == Status.NotFound && i != 0)
                    return isWhole;
                if (status != Status.Ok)
                {
                    _writeLine(status == Status.NotFound ? "there is no repository; pkg repo add <address> adds one" : Failed(status));
                    return false;
                }

                if (!UseIndex(address, out var name))
                    isWhole = false;
                else if (!use(address, name))
                    return isWhole;
            }
        }

        private bool UseIndex(string address, out string name)
        {
            var repository = string.Empty;
            var problem = string.Empty;
            // Without a clock Package says that itself.
            var now = _time.UtcNow(out var nanoseconds) == Status.Ok ? nanoseconds / NanosecondsPerSecond : 0;
            var isTaken = Fetch(address + IndexFile, IPackages.MaxIndexBytes, file => _packages.UseIndex(address, file, now, out repository, out problem), out var status);
            name = repository;
            if (!isTaken || status == Status.Ok)
                return isTaken;
            _writeLine(address + " is not used: " + (problem.Length != 0 ? problem : "status " + ((ulong)status).ToString()));
            return false;
        }

        private bool Next(uint index, out Offered offered)
        {
            var status = _packages.OfferedAt(index, out var isDriver, out var name, out var version, out var file, out var length, out var installed, out var standing);
            offered = new Offered(isDriver, name, version, file, length, installed, standing);
            if (status is not (Status.Ok or Status.NotFound))
                _writeLine(Failed(status));
            return status == Status.Ok;
        }

        private bool Get(string address, Offered offered)
        {
            var problem = string.Empty;
            if (!Fetch(address + offered.File, offered.Length, file => _packages.InstallOffered(offered.IsDriver, offered.Name, offered.Version, file, out problem), out var status))
                return false;
            if (status != Status.Ok)
                _writeLine(offered.Name + " " + offered.Version + " was not installed: " + (problem.Length != 0 ? problem : "status " + ((ulong)status).ToString()));
            return status == Status.Ok;
        }

        // Gets a file of at most so many bytes, and has Package look at it. False when there is no file; that was said then.
        private bool Fetch(string address, ulong most, Func<Endpoint, Status> take, out Status status)
        {
            status = Status.NotFound;
            if (!_fetch(address + " save " + most.ToString()))
                return false;
            status = _open(FileCommands.Fetched, out var file);
            if (status != Status.Ok)
            {
                _writeLine("what was fetched cannot be read: status " + ((ulong)status).ToString());
                return false;
            }

            status = take(file);
            _close(file);
            _remove(FileCommands.Fetched);
            return true;
        }

        private void List()
        {
            for (uint i = 0; ; i++)
            {
                var status = _packages.RepositoryAt(i, out var address, out var name);
                if (status == Status.Ok)
                {
                    _writeLine(address + (name.Length == 0 ? string.Empty : " " + name));
                    continue;
                }

                if (status != Status.NotFound)
                    _writeLine(Failed(status));
                else if (i == 0)
                    _writeLine("there is no repository");
                return;
            }
        }

        private void Add(string address)
        {
            var status = _packages.AddRepository(address, out var added);
            _writeLine(status switch
            {
                Status.Ok => "added " + added + "; pkg available shows what it has",
                Status.AlreadyExists => added + " is there already",
                Status.InvalidArgument => "an address of a repository is like https://example.org/packages/",
                Status.QuotaExceeded => "there are too many repositories",
                _ => Failed(status),
            });
        }

        private void Remove(string address)
        {
            var status = _packages.RemoveRepository(address);
            _writeLine(status switch
            {
                Status.Ok => "removed; what was installed from it stays",
                Status.NotFound => "there is no such repository; pkg repo list has them",
                _ => Failed(status),
            });
        }

        private static string Failed(Status status) =>
            status == Status.DeviceError ? "the list of repositories cannot be read from the system disk" : "pkg failed: status " + ((ulong)status).ToString();

        private readonly struct Offered
        {
            public Offered(bool isDriver, string name, string version, string file, ulong length, string installed, PackageStanding standing)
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
}
