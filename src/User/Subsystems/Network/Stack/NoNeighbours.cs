#nullable enable
namespace DotKernel.NetworkSubsystem
{
    /// <summary>For the loopback interface, where nobody has to be asked for.</summary>
    internal sealed class NoNeighbours : INeighbourQuery
    {
        public static readonly NoNeighbours Instance = new NoNeighbours();

        public void Ask(NetInterface through, IpAddress address, ulong hardwareAddress)
        {
        }
    }
}
