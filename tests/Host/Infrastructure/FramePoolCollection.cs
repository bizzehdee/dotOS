using Xunit;

namespace DotKernel.Tests.Host.Infrastructure;

/// <summary>
/// The tests that use a <see cref="FramePool"/>: page-table code reaches the pool through static function pointers,
/// so only one may be current at a time, and these classes must not run in parallel with each other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FramePoolCollection
{
    public const string Name = "frame pool";
}
