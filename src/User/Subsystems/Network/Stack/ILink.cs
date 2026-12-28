#nullable enable
namespace DotKernel.NetworkSubsystem
{
    /// <summary>What an interface sends to: a card, or the machine itself.</summary>
    internal interface ILink
    {
        /// <summary>Sends it, or drops it when there is no room, and gives it back to the pool once it is done with it.</summary>
        void Send(Packet packet);
    }
}
