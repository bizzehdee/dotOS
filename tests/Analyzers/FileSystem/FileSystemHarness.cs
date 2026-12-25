using DotKernel.Abi;
using DotKernel.FileSystemSubsystem;
using DotKernel.Interfaces;
using DotKernel.Ipc;
using DotKernel.Sdk.Testing;
using DotKernel.Tests.TestFileSystem;
using Xunit;

namespace DotKernel.Tests.Analyzers.FileSystem;

/// <summary>The FileSystem subsystem's requests and sessions (#75) in-process, with drivers over memory, through the generated IPC code.</summary>
internal sealed class FileSystemHarness
{
    private readonly Endpoint _service;
    private ulong _lastVolume = 1000;
    private Endpoint _lastDriver;

    public FileSystemHarness()
    {
        Sessions = new SessionTable(() => 5_000_000);
        Requests = new FileRequests(Mounts, Sessions, Mint, () => Time);
        _service = HostIpc.Serve(new FileSystemDispatcher(Requests));
        Admin = WithBadge(ServiceRoles.Admin);
    }

    public MountTable Mounts { get; } = new();

    public SessionTable Sessions { get; }

    public FileRequests Requests { get; }

    /// <summary>The top directory, as an admin has it.</summary>
    public FileSystemProxy Admin { get; }

    public ulong Time { get; set; } = 1_700_000_000_000_000_000;

    /// <summary>Every badge a session was given.</summary>
    public List<ulong> Badges { get; } = [];

    /// <summary>What minting a capability gives.</summary>
    public Status MintStatus { get; set; } = Status.Ok;

    public FileSystemProxy WithBadge(ulong badge) => new(HostIpc.WithBadge(_service, badge));

    public OpenedDirectory Directory(ulong badge) => new(HostIpc.WithBadge(_service, badge));

    public MountedVolume Mount(IFileSystemDriver driver, params string[] path)
    {
        _lastDriver = HostIpc.Serve(new FileSystemDriverDispatcher(driver));
        var volume = new MountedVolume(++_lastVolume, path, _lastDriver);
        Assert.Equal(Status.Ok, volume.Describe());
        Assert.True(Mounts.Add(volume));
        return volume;
    }

    /// <summary>The driver of the volume that was mounted last dies, before FileSystem hears of it.</summary>
    public void KillDriver() => HostIpc.Stop(_lastDriver);

    private Endpoint Mint(ulong badge, out Status status)
    {
        Badges.Add(badge);
        status = MintStatus;
        return status == Status.Ok ? HostIpc.WithBadge(_service, badge) : default;
    }
}
