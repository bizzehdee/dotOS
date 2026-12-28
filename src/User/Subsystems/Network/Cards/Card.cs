#nullable enable
using DotKernel.Ipc;

namespace DotKernel.NetworkSubsystem
{
    /// <summary>A card that Device published, with its place in the stack.</summary>
    internal sealed class Card
    {
        public Card(ulong publication, Endpoint session, CardLink link, NetInterface place)
        {
            Publication = publication;
            Session = session;
            Link = link;
            Interface = place;
        }

        public ulong Publication { get; }

        public Endpoint Session { get; }

        public CardLink Link { get; }

        public NetInterface Interface { get; }
    }
}
