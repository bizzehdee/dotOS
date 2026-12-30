#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.SoftwareSubsystem
{
    /// <summary>An app that is installed, or something that a repository has, or both.</summary>
    internal sealed class Entry
    {
        public Entry(string name, bool isDriver)
        {
            Name = name;
            IsDriver = isDriver;
        }

        public string Name { get; }

        public bool IsDriver { get; }

        /// <summary>The version that is there; empty for none.</summary>
        public string Installed { get; set; } = string.Empty;

        /// <summary>The one before it, which can come back; empty for none.</summary>
        public string Previous { get; set; } = string.Empty;

        /// <summary>The version that can be installed; empty when there is none, or none that is newer.</summary>
        public string Available { get; set; } = string.Empty;

        /// <summary>Of the repository that has it.</summary>
        public string Address { get; set; } = string.Empty;

        public string Line => Name + (IsDriver ? " (driver)" : string.Empty)
            + (Installed.Length != 0 ? "  " + Installed : string.Empty) + (Available.Length == 0 ? string.Empty : Installed.Length != 0 ? "  -  " + Available + " is newer" : "  " + Available + "  -  not installed");
    }

    /// <summary>
    /// What Software shows and does (#98), without its window: each of these waits for the disk or the network, and gives what to tell the person. For one thread at a time.
    /// Tested on the host.
    /// </summary>
    internal sealed class Catalogue
    {
        private const uint MaxListed = 1024;

        private readonly IPackages _packages;
        private readonly Repositories _repositories;
        private readonly List<string> _said;
        private readonly List<Entry> _offered = new List<Entry>();

        /// <param name="said">Where <paramref name="repositories"/> says what went wrong.</param>
        public Catalogue(IPackages packages, Repositories repositories, List<string> said)
        {
            _packages = packages;
            _repositories = repositories;
            _said = said;
        }

        /// <summary>By name.</summary>
        public List<Entry> Entries { get; private set; } = new List<Entry>();

        /// <summary>The addresses of the repositories.</summary>
        public List<string> Addresses { get; private set; } = new List<string>();

        /// <summary>Reads what is there. What the repositories have stays as it was seen last.</summary>
        public string Refresh()
        {
            var entries = new List<Entry>();
            var status = Status.Ok;
            for (uint i = 0; i < MaxListed && (status = _packages.At(i, out var name, out var version, out var previous)) == Status.Ok; i++)
                Insert(entries, new Entry(name, false) { Installed = version, Previous = previous });
            foreach (var offered in _offered)
            {
                var there = Find(entries, offered.Name, offered.IsDriver);
                if (there == null)
                {
                    Insert(entries, offered);
                }
                else if (there.Installed != offered.Available)
                {
                    there.Available = offered.Available;
                    there.Address = offered.Address;
                }
            }

            Entries = entries;
            var addresses = new List<string>();
            for (uint i = 0; i < MaxListed && _packages.RepositoryAt(i, out var address, out _) == Status.Ok; i++)
                addresses.Add(address);
            Addresses = addresses;
            return status is Status.Ok or Status.NotFound ? string.Empty : "What is installed cannot be read (" + Number(status) + ").";
        }

        /// <summary>Asks every repository what it has.</summary>
        public string Look()
        {
            _said.Clear();
            _offered.Clear();
            var updates = 0;
            var isWhole = _repositories.ForEach("There is no repository yet. Add one under Repositories.", (address, _) =>
            {
                for (uint i = 0; _repositories.Next(i, out var offered); i++)
                {
                    // The first repository that has it counts, as in the shell.
                    if (offered.Standing is not (PackageStanding.New or PackageStanding.Newer) || Find(_offered, offered.Name, offered.IsDriver) != null)
                        continue;
                    updates += offered.Standing == PackageStanding.Newer ? 1 : 0;
                    Insert(_offered, new Entry(offered.Name, offered.IsDriver) { Available = offered.Version, Address = address, Installed = offered.IsDriver ? offered.Installed : string.Empty });
                }

                return true;
            });
            var problem = Refresh();
            if (problem.Length != 0 || !isWhole)
                return problem.Length != 0 ? problem : Said("A repository could not be reached.");
            return updates == 0 ? "There is no update." : updates == 1 ? "There is one update." : "There are " + updates.ToString() + " updates.";
        }

        /// <summary>Installs what is available of it.</summary>
        public string Install(Entry entry)
        {
            _said.Clear();
            // Package goes by one index at a time, and this may not be the last one that it took.
            var isDone = false;
            if (_repositories.UseIndex(entry.Address, out _))
            {
                var isFound = false;
                for (uint i = 0; !isFound && _repositories.Next(i, out var offered); i++)
                {
                    if (offered.Name != entry.Name || offered.IsDriver != entry.IsDriver || offered.Version != entry.Available)
                        continue;
                    isFound = true;
                    isDone = _repositories.Get(entry.Address, offered);
                }

                if (!isFound && _said.Count == 0)
                    _said.Add("The repository does not have it any more. Look for updates again.");
            }

            if (!isDone)
                return Said(entry.Name + " could not be fetched.");
            Forget(entry);
            var problem = Refresh();
            return problem.Length != 0 ? problem : entry.Name + " " + entry.Available + " is installed." + (entry.IsDriver ? " It is used after a restart." : string.Empty);
        }

        public string Rollback(Entry entry)
        {
            var status = _packages.Rollback(entry.Name, out var version);
            var problem = Refresh();
            return status == Status.NotFound ? "There is no version of " + entry.Name + " before this one." : status != Status.Ok ? entry.Name + " stays as it is (" + Number(status) + ")."
                : problem.Length != 0 ? problem : entry.Name + " is " + version + " again.";
        }

        public string Remove(Entry entry, bool withData)
        {
            var status = _packages.Uninstall(entry.Name, withData);
            var problem = Refresh();
            return status != Status.Ok ? entry.Name + " could not be removed (" + Number(status) + ")." : problem.Length != 0 ? problem
                : entry.Name + (withData ? " and its data are removed." : " is removed. Its data is still in /Data/" + entry.Name + ".");
        }

        public string AddRepository(string address)
        {
            var status = _packages.AddRepository(address.Trim(), out var added);
            Refresh();
            return status switch
            {
                Status.Ok => added + " is added. Look for updates to see what it has.",
                Status.AlreadyExists => added + " is there already.",
                Status.InvalidArgument => "An address of a repository is like https://example.org/packages/",
                Status.QuotaExceeded => "There are too many repositories.",
                _ => "It could not be added (" + Number(status) + ").",
            };
        }

        public string RemoveRepository(string address)
        {
            var status = _packages.RemoveRepository(address);
            for (var i = _offered.Count - 1; status == Status.Ok && i >= 0; i--)
            {
                if (_offered[i].Address == address)
                    _offered.RemoveAt(i);
            }

            Refresh();
            return status == Status.Ok ? "It is removed. What was installed from it stays." : "It could not be removed (" + Number(status) + ").";
        }

        private void Forget(Entry entry)
        {
            if (Find(_offered, entry.Name, entry.IsDriver) is { } offered)
                _offered.Remove(offered);
        }

        private string Said(string otherwise) => _said.Count == 0 ? otherwise : _said[0];

        private static string Number(Status status) => "status " + ((ulong)status).ToString();

        private static Entry? Find(List<Entry> entries, string name, bool isDriver)
        {
            foreach (var entry in entries)
            {
                if (entry.Name == name && entry.IsDriver == isDriver)
                    return entry;
            }

            return null;
        }

        private static void Insert(List<Entry> entries, Entry entry)
        {
            var at = 0;
            while (at < entries.Count && string.CompareOrdinal(entries[at].Name, entry.Name) <= 0)
                at++;
            entries.Insert(at, entry);
        }
    }
}
