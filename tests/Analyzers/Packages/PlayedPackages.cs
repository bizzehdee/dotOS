using DotOS.Abi;
using DotOS.Interfaces;
using DotOS.Ipc;

namespace DotOS.Tests.Analyzers.Packages;

/// <summary>A Package subsystem for a test, which overrides what it needs. Nothing else may be called.</summary>
internal abstract class PlayedPackages : IPackages
{
    public virtual Status Install(Endpoint file, out string name, out string version, out string problem) => throw new NotSupportedException();

    public virtual Status Rollback(string name, out string version) => throw new NotSupportedException();

    public virtual Status Uninstall(string name, bool withData) => throw new NotSupportedException();

    public virtual Status At(uint index, out string name, out string version, out string previous) => throw new NotSupportedException();

    public virtual Status Program(string name, out MemoryObject program) => throw new NotSupportedException();

    public virtual Status UseKey(string pem) => throw new NotSupportedException();

    public virtual Status UsePrompt(Endpoint console) => throw new NotSupportedException();

    public virtual Status BeginDeploy(ulong length) => throw new NotSupportedException();

    public virtual Status DeployPart(ReadOnlySpan<byte> data) => throw new NotSupportedException();

    public virtual Status EndDeploy(out string name, out string version, out string problem) => throw new NotSupportedException();

    public virtual Status ReserveNames(MemoryObject list, uint length) => throw new NotSupportedException();

    public virtual Status UseRoots(MemoryObject list, uint length) => throw new NotSupportedException();

    public virtual Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue) => throw new NotSupportedException();

    public virtual Status RootAt(uint index, out string name, out string fingerprint, out bool isAdded, out bool isTrusted) => throw new NotSupportedException();

    public virtual Status AddRoot(Endpoint file, out string name, out string problem) => throw new NotSupportedException();

    public virtual Status SetRootTrusted(string fingerprint, bool isTrusted, out string name) => throw new NotSupportedException();

    public virtual Status RepositoryAt(uint index, out string address, out string name) => throw new NotSupportedException();

    public virtual Status AddRepository(string address, out string added) => throw new NotSupportedException();

    public virtual Status RemoveRepository(string address) => throw new NotSupportedException();

    public virtual Status UseIndex(string address, Endpoint file, ulong unixSeconds, out string name, out string problem) => throw new NotSupportedException();

    public virtual Status OfferedAt(uint index, out bool isDriver, out string name, out string version, out string file, out ulong length, out string installed, out PackageStanding standing) => throw new NotSupportedException();

    public virtual Status SystemVersions(out string version, out bool hasPrevious, out string previous) => throw new NotSupportedException();

    public virtual Status RollbackSystem(out string version) => throw new NotSupportedException();

    public virtual Status InstallOffered(bool isDriver, string name, string version, Endpoint file, out string problem) => throw new NotSupportedException();
}
