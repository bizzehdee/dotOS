#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Subsystems;

namespace DotKernel.PackageSubsystem
{
    /// <summary>A place that packages come from (#92).</summary>
    internal sealed class Repository
    {
        public Repository(string address, string name, ulong number)
        {
            Address = address;
            Name = name;
            Number = number;
        }

        /// <summary>Of its directory, with a slash at the end.</summary>
        public string Address { get; }

        /// <summary>What its first index said; empty until then.</summary>
        public string Name { get; set; }

        /// <summary>The highest that an index of it had.</summary>
        public ulong Number { get; set; }
    }

    /// <summary>
    /// The repositories that the owner added (#92), and how far each has come. The numbers are kept on the disk, since a server, or who took it over, could otherwise give
    /// an index from before a mistake was mended. For one thread at a time. Pure: tested on the host.
    /// </summary>
    internal sealed class RepositoryList
    {
        /// <summary>In <c>/Apps</c>, where no app can have this name.</summary>
        public const string DirectoryName = "known repositories";

        private const string Start = "https://";
        private const string NoName = "-";
        private const int MaxRepositories = 16;
        private const int MaxAddress = 256;
        private const int MaxDigits = 9;

        private readonly OwnersFile _file;
        private readonly List<Repository> _all = new List<Repository>();

        /// <param name="files"><c>/Apps</c>.</param>
        public RepositoryList(OpenedDirectory files) => _file = new OwnersFile(files, DirectoryName, "list");

        /// <summary><see cref="Status.NotFound"/> past the last.</summary>
        public Status At(uint index, out Repository? repository)
        {
            repository = null;
            var status = Load();
            if (status != Status.Ok)
                return status;
            if (index >= (uint)_all.Count)
                return Status.NotFound;
            repository = _all[(int)index];
            return Status.Ok;
        }

        /// <param name="address">Of a directory, over HTTPS; <see cref="Status.InvalidArgument"/> for another.</param>
        /// <param name="added">As it is kept.</param>
        public Status Add(string address, out string added)
        {
            added = WithSlash(address);
            if (!IsAddress(added))
                return Status.InvalidArgument;
            var status = Load();
            if (status != Status.Ok)
                return status;
            if (Find(added) != null)
                return Status.AlreadyExists;
            if (_all.Count == MaxRepositories)
                return Status.QuotaExceeded;
            _all.Add(new Repository(added, string.Empty, 0));
            return Save();
        }

        /// <summary>Forgets it, also how far it had come.</summary>
        public Status Remove(string address)
        {
            var status = Load();
            if (status != Status.Ok)
                return status;
            var known = Find(WithSlash(address));
            if (known == null)
                return Status.NotFound;
            _all.Remove(known);
            return Save();
        }

        /// <summary>
        /// Whether an index that the build key signed is the present one of the repository at <paramref name="address"/>; remembers its number. After anything but Ok it must
        /// not be used, and <paramref name="problem"/> says why.
        /// </summary>
        /// <param name="unixSeconds">What time it is; 0 when nobody knows.</param>
        public Status Accept(string address, RepositoryIndex index, long unixSeconds, out string problem)
        {
            problem = "the system volume cannot be used";
            var status = Load();
            if (status != Status.Ok)
                return status;
            problem = "there is no such repository";
            var known = Find(address);
            if (known == null)
                return Status.NotFound;
            problem = "nobody knows what time it is, so neither whether the index is still good";
            if (unixSeconds <= 0)
                return Status.WouldBlock;
            problem = "its index has expired; whoever keeps the repository has to sign a new one";
            if (unixSeconds > index.Expires)
                return Status.TimedOut;
            problem = "it is the repository " + index.Name + " now, and was " + known.Name;
            if (known.Name.Length != 0 && known.Name != index.Name)
                return Status.MissingRights;
            problem = "its index is an older one: number " + index.Number.ToString() + ", after " + known.Number.ToString();
            if (index.Number < known.Number)
                return Status.MissingRights;
            problem = string.Empty;
            if (known.Name == index.Name && known.Number == index.Number)
                return Status.Ok;
            known.Name = index.Name;
            known.Number = index.Number;
            status = Save();
            if (status != Status.Ok)
                problem = "the system volume cannot be used";
            return status;
        }

        private static string WithSlash(string address) => address.Length != 0 && address[address.Length - 1] != '/' ? address + "/" : address;

        // The program that fetches reads the rest of it.
        private static bool IsAddress(string text)
        {
            if (!text.StartsWith(Start) || text.Length > MaxAddress || text.Length < Start.Length + 2 || text[Start.Length] == '/')
                return false;
            foreach (var each in text.AsSpan())
            {
                if (each is <= ' ' or > '~' or '?' or '#' or '@' or '\\')
                    return false;
            }

            return true;
        }

        private Repository? Find(string address)
        {
            foreach (var each in _all)
            {
                if (each.Address == address)
                    return each;
            }

            return null;
        }

        private Status Load() => _file.Load(_all.Clear, TryRead);

        private Status Save()
        {
            var text = new ByteText();
            foreach (var each in _all)
                text.Add(each.Address + " " + (each.Name.Length == 0 ? NoName : each.Name) + " " + each.Number.ToString()).EndLine();
            return _file.Save(text.ToArray());
        }

        private bool TryRead(byte[] content)
        {
            var lines = ByteText.Read(content).Split('\n');
            if (lines[lines.Length - 1].Length != 0)
                return false;
            for (var i = 0; i < lines.Length - 1; i++)
            {
                var parts = lines[i].Split(' ');
                if (parts.Length != 3 || !IsAddress(parts[0]) || (parts[1] != NoName && !FileNames.IsSafe(parts[1])) || !Decimal.TryParse(parts[2], MaxDigits, out var number))
                    return false;
                _all.Add(new Repository(parts[0], parts[1] == NoName ? string.Empty : parts[1], number));
            }

            return true;
        }
    }
}
