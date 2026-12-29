#nullable enable

namespace DotKernel.NetworkSubsystem
{
    /// <summary>What a caller began and fetches later.</summary>
    internal interface IRequest
    {
        bool IsWaiting { get; }
    }
}
