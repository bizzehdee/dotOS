#nullable enable

namespace DotOS.NetworkSubsystem
{
    /// <summary>What a caller began and fetches later.</summary>
    internal interface IRequest
    {
        bool IsWaiting { get; }
    }
}
