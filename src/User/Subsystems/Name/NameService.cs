using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.Name
{
    /// <summary>
    /// <see cref="INameService"/> over a <see cref="NameRegistry"/> (#48). The caller is the badge of the capability its
    /// call came through. A registered capability is kept narrowed to Send and Transfer, so Name never holds or hands out
    /// more; every capability it does not keep is closed, so no caller can fill Name's table. Delegators get new identities
    /// minted on Name's own endpoint (#49).
    /// </summary>
    internal sealed class NameService : INameService
    {
        private const Rights Kept = Rights.Send | Rights.Transfer;

        private readonly NameRegistry _registry = new NameRegistry();
        private readonly NameIdentities _identities = new NameIdentities();
        private readonly Endpoint _endpoint;

        /// <summary>Serves on <paramref name="endpoint"/>, which must carry Duplicate, Send and Transfer for minting.</summary>
        public NameService(Endpoint endpoint) => _endpoint = endpoint;

        public Status Register(string name, Endpoint service)
        {
            var status = Keep(service, out var kept);
            if (status != Status.Ok)
                return status;
            status = _registry.Register(name, IpcServer.CallerBadge, kept.Handle, out var replaced);
            if (status != Status.Ok)
                kept.Close();
            else if (replaced != 0)
                new Endpoint(replaced).Close();
            return status;
        }

        public Status Lookup(string name, out Endpoint service)
        {
            var status = _registry.Lookup(name, out var handle);
            service = new Endpoint(status == Status.Ok ? handle : 0);
            return status;
        }

        public Status Unregister(string name)
        {
            var status = _registry.Unregister(name, IpcServer.CallerBadge, out var removed);
            if (status == Status.Ok)
                new Endpoint(removed).Close();
            return status;
        }

        public Status NewIdentity(out Endpoint identity)
        {
            identity = default;
            var status = _identities.TryMint(IpcServer.CallerBadge, out var badge);
            if (status != Status.Ok)
                return status;
            identity = _endpoint.ForSending(badge, out status);
            if (status != Status.Ok)
                return status;

            // The caller's copy is a child of this one, and stays when this one closes.
            IpcServer.ReleaseAfterReply(identity.Handle);
            return Status.Ok;
        }

        // The capability as Name keeps it: Send and Transfer exactly, narrowed when it carries more and can be. The one that
        // arrived is closed unless it is the one kept.
        private static Status Keep(Endpoint service, out Endpoint kept)
        {
            kept = default;
            var status = service.GetRights(out var rights);
            if (status != Status.Ok || (rights & Kept) != Kept)
            {
                service.Close();
                return status != Status.Ok ? status : Status.MissingRights;
            }

            if (rights == Kept)
            {
                kept = service;
                return Status.Ok;
            }

            if ((rights & Rights.Duplicate) == 0)
            {
                service.Close();
                return Status.MissingRights;
            }

            kept = service.Narrow(Kept, out status);
            service.Close();
            return status;
        }
    }
}
