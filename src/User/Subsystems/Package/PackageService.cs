#nullable enable
using System;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Subsystems;
using DotKernel.User.Runtime;

namespace DotKernel.PackageSubsystem
{
    /// <summary><see cref="IPackages"/> (#78) over a <see cref="PackageStore"/>, one call at a time. What changes them is in the audit log.</summary>
    internal sealed class PackageService : IPackages
    {
        private const int BufferBytes = 64 * 1024;
        private const string Question = "Let a computer on this machine's debug port install and replace apps and drivers until it restarts?";

        private readonly Func<P384PublicKey, PackageStore> _open;
        private readonly Action<string> _audit;
        private readonly PackageInbox _inbox;
        private readonly OwnerConsent _deploying;
        private Lock _lock = new Lock();
        private readonly DriverStore _drivers;
        private PackageStore? _store;
        private P384PublicKey? _key;

        /// <param name="open">The store that takes what a key signed.</param>
        /// <param name="inbox">Where a package is put together that is deployed.</param>
        public PackageService(Func<P384PublicKey, PackageStore> open, DriverStore drivers, PackageInbox inbox, Action<string> audit)
        {
            _drivers = drivers;
            _inbox = inbox;
            _deploying = new OwnerConsent(Question, yes => Report(yes ? "developer mode: apps and drivers may be deployed until restart" : "developer mode: deploying refused"));
            _open = open;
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
            if (!IsAdmin())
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

        // Whatever is wrong with a package, the apps' store says.
        private Status Install(PackageStore store, OpenedFile package, bool isDeployed, out PackageHeader? header, out string problem) =>
            PackageReader.Open(package, _key!, out header, out var contents, out problem) == Status.Ok && header?.Kind == DriverStore.Kind
                ? _drivers.Install(package, header, contents, isDeployed, out problem)
                : store.Install(package, isDeployed, out header, out problem);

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
