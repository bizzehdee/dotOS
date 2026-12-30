#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.ShellSubsystem
{
    /// <summary>
    /// The shell's <c>pkg repo</c>, <c>pkg available</c>, <c>pkg update</c> and <c>pkg install</c> by name (#92). What they do is in <see cref="Repositories"/>.
    /// Tested on the host.
    /// </summary>
    internal sealed class RepositoryCommands
    {
        private const string Usage = "usage: pkg repo list | pkg repo add|remove <address>";
        private const string None = "there is no repository; pkg repo add <address> adds one";

        private readonly IPackages _packages;
        private readonly Repositories _repositories;
        private readonly Action<string> _writeLine;

        public RepositoryCommands(IPackages packages, Repositories repositories, Action<string> writeLine)
        {
            _packages = packages;
            _repositories = repositories;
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
        public void ShowAvailable() => _repositories.ForEach(None, (address, name) =>
        {
            for (uint i = 0; _repositories.Next(i, out var offered); i++)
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
            var isWhole = _repositories.ForEach(None, (address, name) =>
            {
                for (uint i = 0; _repositories.Next(i, out var offered); i++)
                {
                    if (offered.Standing != PackageStanding.Newer)
                        continue;
                    if (!_repositories.Get(address, offered))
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
            var isWhole = _repositories.ForEach(None, (address, name) =>
            {
                for (uint i = 0; _repositories.Next(i, out var offered); i++)
                {
                    if (offered.Name != wanted)
                        continue;
                    isFound = true;
                    if (offered.Standing is PackageStanding.New or PackageStanding.Newer)
                    {
                        if (_repositories.Get(address, offered))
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
                    _writeLine(Repositories.Failed(status));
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
                _ => Repositories.Failed(status),
            });
        }

        private void Remove(string address)
        {
            var status = _packages.RemoveRepository(address);
            _writeLine(status switch
            {
                Status.Ok => "removed; what was installed from it stays",
                Status.NotFound => "there is no such repository; pkg repo list has them",
                _ => Repositories.Failed(status),
            });
        }
    }
}
