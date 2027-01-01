#nullable enable
using System;
using DotOS.Abi;
using DotOS.Crypto;
using DotOS.Interfaces;
using DotOS.Ipc;
using DotOS.Subsystems;
using DotOS.Tls;
using DotOS.User.Runtime;

namespace DotOS.PackageSubsystem
{
    /// <summary><see cref="IPackages"/> (#78) over a <see cref="PackageStore"/>, one call at a time. What changes them is in the audit log.</summary>
    internal sealed class PackageService : IPackages
    {
        private const int BufferBytes = 64 * 1024;
        private const int MaxNamesBytes = 64 * 1024;
        private const string Question = "Let a computer on this machine's debug port install and replace apps and drivers until it restarts?";

        private readonly Func<P384PublicKey, PackageStore> _open;
        private readonly Action<string> _audit;
        private readonly PackageInbox _inbox;
        private readonly OwnerConsent _deploying;
        private readonly TrustStore _trust;
        private readonly RepositoryList _repositories;
        private RepositoryIndex? _offered;                  // of the repository that was asked last
        private Lock _trustLock = new Lock();               // of its own, as an app that connects must not wait for one that is installed
        private bool _hasRoots;
        private bool _hasNames;
        private Lock _lock = new Lock();
        private readonly DriverStore _drivers;
        private readonly Func<P384PublicKey, SystemStore> _openSystem;
        private PackageStore? _store;
        private SystemStore? _system;
        private P384PublicKey? _key;

        /// <param name="open">The store that takes what a key signed.</param>
        /// <param name="openSystem">The same for whole systems.</param>
        /// <param name="inbox">Where a package is put together that is deployed.</param>
        public PackageService(Func<P384PublicKey, PackageStore> open, Func<P384PublicKey, SystemStore> openSystem, DriverStore drivers, PackageInbox inbox, TrustStore trust, RepositoryList repositories, Action<string> audit)
        {
            _trust = trust;
            _repositories = repositories;
            _drivers = drivers;
            _inbox = inbox;
            _deploying = new OwnerConsent(Question, yes => Report(yes ? "developer mode: apps and drivers may be deployed until restart" : "developer mode: deploying refused"));
            _open = open;
            _openSystem = openSystem;
            _audit = audit;
        }

        public Status Install(Endpoint file, out string name, out string version, out string problem)
        {
            name = version = problem = string.Empty;
            var store = _store;
            if (!IsAdmin() || store == null)
            {
                file.Close();
                return IsAdmin() ? Status.WouldBlock : Status.MissingRights;
            }

            var status = OpenedFile.From(file, out var package);
            if (status != Status.Ok)
            {
                file.Close();
                problem = "the package cannot be read";
                return status;
            }

            _lock.Enter();
            status = Install(store, package, false, out var header, out problem);
            _lock.Exit();
            package.Leave();
            ReportInstalled(status, header, "install", "installed", problem, out name, out version);
            return status;
        }

        public Status Rollback(string name, out string version)
        {
            version = string.Empty;
            if (!IsAdmin())
                return Status.MissingRights;
            if (_store is not { } store)
                return Status.WouldBlock;
            _lock.Enter();
            var status = store.Rollback(name, out var now);
            _lock.Exit();
            if (status != Status.Ok)
                return status;
            version = now.ToString();
            Report("rolled " + name + " back to " + version);
            return status;
        }

        public Status SystemVersions(out string version, out bool hasPrevious, out string previous)
        {
            version = previous = string.Empty;
            hasPrevious = false;
            if (!IsAdmin())
                return Status.MissingRights;
            if (_system is not { } system)
                return Status.WouldBlock;
            _lock.Enter();
            var status = system.Look(out version, out hasPrevious, out previous);
            _lock.Exit();
            return status;
        }

        public Status RollbackSystem(out string version)
        {
            version = string.Empty;
            if (!IsAdmin())
                return Status.MissingRights;
            if (_system is not { } system)
                return Status.WouldBlock;
            _lock.Enter();
            var status = system.Rollback(out version);
            _lock.Exit();
            if (status == Status.Ok)
                Report("rolled the system back to " + (version.Length != 0 ? version : "the one that the disk was written with"));
            return status;
        }

        public Status Uninstall(string name, bool withData)
        {
            if (!IsAdmin())
                return Status.MissingRights;
            if (_store is not { } store)
                return Status.WouldBlock;
            _lock.Enter();
            var status = store.Uninstall(name, withData);
            _lock.Exit();
            if (status != Status.NotFound)
                Report((status == Status.Ok ? "removed " : "could not wholly remove ") + name + (withData ? " with its data" : " and kept its data"));
            return status;
        }

        public Status At(uint index, out string name, out string version, out string previous)
        {
            name = version = previous = string.Empty;
            if (!IsAdmin() && !ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Desktop))
                return Status.MissingRights;
            if (_store is not { } store)
                return Status.WouldBlock;
            _lock.Enter();
            var status = store.At(index, out var app);
            if (app?.Current != null)
            {
                name = app.Name;
                version = app.Current.Header.Version.ToString();
                previous = app.Previous?.Header.Version.ToString() ?? string.Empty;
            }

            _lock.Exit();
            return status;
        }

        public Status Program(string name, out MemoryObject program)
        {
            program = default;
            if (IpcServer.CallerBadge != IPackages.ApiNativeBadge)
                return Status.MissingRights;
            if (_store is not { } store)
                return Status.WouldBlock;
            PageBuffer? memory = null;
            _lock.Enter();
            var status = store.Program(name, (file, length) => Load(file, length, out memory));
            _lock.Exit();
            if (status == Status.Ok && memory != null)
                program = memory.Detach();
            else
                memory?.Close();
            return status;
        }

        public Status UseKey(string pem)
        {
            if (IpcServer.CallerBadge != IPackages.InitBadge || _store != null)
                return Status.MissingRights;
            var key = P384PublicKey.FromPem(pem);
            if (key == null)
                return Status.InvalidArgument;
            _key = key;
            _system = _openSystem(key);
            _store = _open(key);
            return Status.Ok;
        }

        public Status UsePrompt(Endpoint console)
        {
            if (IpcServer.CallerBadge == IPackages.InitBadge)
                return _deploying.UsePrompt(console);
            console.Close();
            return Status.MissingRights;
        }

        public Status BeginDeploy(ulong length)
        {
            if (IpcServer.CallerBadge != IPackages.DeployBadge)
                return Status.MissingRights;
            if (length == 0 || length > IPackages.MaxDeployBytes)
                return Status.InvalidArgument;
            var status = _deploying.Request();
            if (status != Status.Ok)
                return status;
            _lock.Enter();
            status = _inbox.Begin(length);
            _lock.Exit();
            return status;
        }

        public Status DeployPart(ReadOnlySpan<byte> data)
        {
            if (!MayDeploy())
                return Status.MissingRights;
            _lock.Enter();
            var status = _inbox.Add(data);
            _lock.Exit();
            return status;
        }

        public Status EndDeploy(out string name, out string version, out string problem)
        {
            name = version = problem = string.Empty;
            if (!MayDeploy())
                return Status.MissingRights;
            if (_store is not { } store)
                return Status.InvalidArgument;
            PackageHeader? header = null;
            _lock.Enter();
            var status = _inbox.End(out var package);
            if (package != null)
                status = Install(store, package, true, out header, out problem);
            else
                problem = "some of it is missing";
            _inbox.Discard();
            _lock.Exit();
            ReportInstalled(status, header, "deploy", "deployed", problem, out name, out version);
            return status;
        }

        public Status UseRoots(MemoryObject list, uint length)
        {
            if (IpcServer.CallerBadge != IPackages.InitBadge || _hasRoots)
            {
                list.Close();
                return Status.MissingRights;
            }

            var bytes = Take(list, length, TrustStore.MaxListBytes, out var status);
            if (bytes == null)
                return status;
            _trustLock.Enter();
            _hasRoots = true;
            if (status == Status.Ok && !_trust.Use(bytes))
                status = Status.InvalidArgument;
            _trustLock.Exit();
            return status;
        }

        public Status ReserveNames(MemoryObject list, uint length)
        {
            if (IpcServer.CallerBadge != IPackages.InitBadge || _hasNames || _store == null)
            {
                list.Close();
                return Status.MissingRights;
            }

            var bytes = Take(list, length, MaxNamesBytes, out var status);
            if (status != Status.Ok || bytes == null)
                return status;
            var text = new char[bytes.Length];
            for (var i = 0; i < text.Length; i++)
                text[i] = (char)bytes[i];
            _lock.Enter();
            _hasNames = true;
            _store.Reserve(new string(text).Split('\n'));
            _lock.Exit();
            return Status.Ok;
        }

        // What Init sent; nothing with InvalidArgument when it is too long.
        private static byte[]? Take(MemoryObject list, uint length, int most, out Status status)
        {
            var memory = PageBuffer.Open(list, out status);
            if (memory == null)
                return null;
            var bytes = length <= (uint)memory.Length && length <= (uint)most ? new byte[length] : null;
            status = bytes == null ? Status.InvalidArgument : memory.Read(0, bytes);
            memory.Close();
            return bytes;
        }

        public Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue)
        {
            key = Array.Empty<byte>();
            notAfter = lastIssue = 0;
            if (IpcServer.CallerBadge != IPackages.ApiNativeBadge && !IsAdmin())
                return Status.MissingRights;
            if (!_hasRoots)
                return Status.WouldBlock;
            _trustLock.Enter();
            var status = _trust.Find(subjectHash, index, out var authority);
            _trustLock.Exit();
            if (authority == null)
                return status;
            key = authority.Certificate.KeyInfo;
            notAfter = (ulong)authority.Certificate.NotAfter;
            lastIssue = (ulong)authority.LastIssue;
            return status;
        }

        public Status RootAt(uint index, out string name, out string fingerprint, out bool isAdded, out bool isTrusted)
        {
            name = fingerprint = string.Empty;
            isAdded = isTrusted = false;
            if (!IsAdmin())
                return Status.MissingRights;
            _trustLock.Enter();
            var status = _trust.At(index, out var authority, out isTrusted);
            _trustLock.Exit();
            if (authority == null)
                return status;
            name = authority.Certificate.DisplayName;
            fingerprint = authority.Fingerprint;
            isAdded = authority.IsAdded;
            return status;
        }

        public Status AddRoot(Endpoint file, out string name, out string problem)
        {
            name = problem = string.Empty;
            if (!IsAdmin())
            {
                file.Close();
                return Status.MissingRights;
            }

            var status = ReadWhole(file, Certificate.MaxBytes * 2, out var bytes);        // as text it is a third longer
            if (status != Status.Ok)
            {
                problem = "it cannot be read";
                return status;
            }

            _trustLock.Enter();
            status = _trust.Add(bytes, out var authority, out problem);
            _trustLock.Exit();
            name = authority?.Certificate.DisplayName ?? string.Empty;
            if (authority != null)
                Report((status == Status.Ok ? "trusts the authority " : "did not add the authority ") + name + " " + authority.Fingerprint);
            return status;
        }

        public Status SetRootTrusted(string fingerprint, bool isTrusted, out string name)
        {
            name = string.Empty;
            if (!IsAdmin())
                return Status.MissingRights;
            _trustLock.Enter();
            var status = _trust.SetTrusted(fingerprint, isTrusted, out var authority);
            _trustLock.Exit();
            name = authority?.Certificate.DisplayName ?? string.Empty;
            if (authority != null && status != Status.NotFound)
                Report((status == Status.Ok ? (isTrusted ? "trusts again " : "no longer trusts ") : "did not change the trust in ") + name + " " + authority.Fingerprint);
            return status;
        }

        public Status RepositoryAt(uint index, out string address, out string name)
        {
            address = name = string.Empty;
            if (!IsAdmin())
                return Status.MissingRights;
            _lock.Enter();
            var status = _repositories.At(index, out var repository);
            if (repository != null)
            {
                address = repository.Address;
                name = repository.Name;
            }

            _lock.Exit();
            return status;
        }

        public Status AddRepository(string address, out string added)
        {
            added = string.Empty;
            if (!IsAdmin())
                return Status.MissingRights;
            _lock.Enter();
            var status = _repositories.Add(address, out added);
            _lock.Exit();
            if (status == Status.Ok)
                Report("takes packages from " + added);
            return status;
        }

        public Status RemoveRepository(string address)
        {
            if (!IsAdmin())
                return Status.MissingRights;
            _lock.Enter();
            var status = _repositories.Remove(address);
            _offered = null;
            _lock.Exit();
            if (status == Status.Ok)
                Report("no longer takes packages from " + address);
            return status;
        }

        public Status UseIndex(string address, Endpoint file, ulong unixSeconds, out string name, out string problem)
        {
            name = problem = string.Empty;
            if (!IsAdmin() || _key == null)
            {
                file.Close();
                return IsAdmin() ? Status.WouldBlock : Status.MissingRights;
            }

            var status = ReadWhole(file, IPackages.MaxIndexBytes, out var text);
            if (status != Status.Ok)
            {
                problem = "its index cannot be read";
                return status;
            }

            _lock.Enter();
            _offered = null;
            var index = RepositoryIndex.Read(text, _key, out problem);
            status = index == null ? Status.MissingRights : _repositories.Accept(address, index, (long)unixSeconds, out problem);
            if (status == Status.Ok)
            {
                _offered = index;
                name = index!.Name;
            }

            _lock.Exit();
            if (status != Status.Ok)
                Report("did not take the index of " + address + ": " + problem);
            return status;
        }

        public Status OfferedAt(uint index, out bool isDriver, out string name, out string version, out string file, out ulong length, out string installed, out PackageStanding standing)
        {
            isDriver = false;
            name = version = file = installed = string.Empty;
            length = 0;
            standing = PackageStanding.New;
            if (!IsAdmin())
                return Status.MissingRights;
            if (_store is not { } store)
                return Status.WouldBlock;
            _lock.Enter();
            var status = Status.NotFound;
            if (_offered is { } offered && index < (uint)offered.Packages.Count)
            {
                var package = offered.Packages[(int)index];
                isDriver = package.Kind == DriverStore.Kind;
                name = package.Name;
                version = package.Version.ToString();
                file = package.File;
                length = package.Length;
                var isPartOfSystem = false;
                status = isDriver ? _drivers.Installed(name, out installed, out isPartOfSystem) : store.Installed(name, out installed);
                if (status == Status.Ok)
                {
                    standing = isPartOfSystem ? PackageStanding.PartOfSystem
                        : PackageVersion.TryParse(installed, out var present) && present.CompareTo(package.Version) >= 0 ? PackageStanding.NotNewer : PackageStanding.Newer;
                }

                if (status == Status.NotFound)
                    status = Status.Ok;
            }

            _lock.Exit();
            return status;
        }

        public Status InstallOffered(bool isDriver, string name, string version, Endpoint file, out string problem)
        {
            problem = string.Empty;
            var store = _store;
            if (!IsAdmin() || store == null)
            {
                file.Close();
                return IsAdmin() ? Status.WouldBlock : Status.MissingRights;
            }

            var status = OpenedFile.From(file, out var package);
            if (status != Status.Ok)
            {
                file.Close();
                problem = "the package cannot be read";
                return status;
            }

            _lock.Enter();
            var offered = _offered?.Find(isDriver ? DriverStore.Kind : PackageStore.Kind, name);
            PackageHeader? header = null;
            if (offered == null || offered.Version.ToString() != version)
            {
                status = Status.NotFound;
                problem = "the repository does not have it";
            }
            else
            {
                status = PackageReader.Open(package, _key!, out header, out _, out problem);
                if (status == Status.Ok && !offered.Is(header!))
                {
                    status = Status.InvalidArgument;
                    problem = "it is not the package that the repository's index has";
                }

                if (status == Status.Ok)
                    status = Install(store, package, false, out header, out problem);
            }

            _lock.Exit();
            package.Leave();
            ReportInstalled(status, header, "install", "installed", problem, out _, out _);
            return status;
        }

        // Closes the file. Status.InvalidArgument when it is longer than that.
        private static Status ReadWhole(Endpoint file, ulong most, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            var status = OpenedFile.From(file, out var opened);
            if (status != Status.Ok)
            {
                file.Close();
                return status;
            }

            status = opened.Length(out var length);
            if (status == Status.Ok && length > most)
                status = Status.InvalidArgument;
            if (status == Status.Ok)
            {
                bytes = new byte[length];
                status = opened.Read(bytes, out var read);
                if (status == Status.Ok && read != bytes.Length)
                    status = Status.DeviceError;
            }

            opened.Leave();
            return status;
        }

        // Whatever is wrong with a package, the apps' store says.
        private Status Install(PackageStore store, OpenedFile package, bool isDeployed, out PackageHeader? header, out string problem)
        {
            if (PackageReader.Open(package, _key!, out header, out var contents, out problem) == Status.Ok && header != null)
            {
                if (header.Kind == DriverStore.Kind)
                    return _drivers.Install(package, header, contents, isDeployed, out problem);
                if (header.Kind == SystemStore.Kind && !isDeployed)
                    return _system!.Install(package, header, contents, out problem);
            }

            return store.Install(package, isDeployed, out header, out problem);
        }

        private bool MayDeploy() => IpcServer.CallerBadge == IPackages.DeployBadge && _deploying.IsGiven;

        private void ReportInstalled(Status status, PackageHeader? header, string verb, string done, string problem, out string name, out string version)
        {
            name = header?.Name ?? string.Empty;
            version = header?.Version.ToString() ?? string.Empty;
            var what = header == null ? "a package" : name + " " + version;
            Report(status == Status.Ok ? done + " " + what : "did not " + verb + " " + what + ": " + problem);
        }

        private static Status Load(OpenedFile file, int length, out PageBuffer? memory)
        {
            memory = PageBuffer.Allocate((length + PageBuffer.PageBytes - 1) / PageBuffer.PageBytes, out var status);
            var buffer = new byte[BufferBytes];
            for (var at = 0; status == Status.Ok && at < length;)
            {
                var part = new Span<byte>(buffer).Slice(0, length - at < BufferBytes ? length - at : BufferBytes);
                status = file.Read(part, out var read);
                if (status == Status.Ok && read != part.Length)
                    status = Status.InvalidArgument;
                if (status == Status.Ok)
                    status = memory!.Write(at, part);
                at += part.Length;
            }

            return status;
        }

        private static bool IsAdmin() => ServiceRoles.Has(IpcServer.CallerBadge, ServiceRoles.Admin);

        private void Report(string what)
        {
            Debug.Print(what);
            _audit(what);
        }
    }
}
