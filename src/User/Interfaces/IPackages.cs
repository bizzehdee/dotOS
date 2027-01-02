using System;
using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>What a package of a repository (#92) is to what is installed.</summary>
    public enum PackageStanding : byte
    {
        /// <summary>Nothing by its name is installed.</summary>
        New,
        Newer,

        /// <summary>The same version is installed, or a newer one.</summary>
        NotNewer,

        /// <summary>A driver of the initrd's, which only a new system replaces.</summary>
        PartOfSystem,
    }

    /// <summary>
    /// The Package subsystem (#78, plan §14.4): the apps that are installed on the system volume. Those with <see cref="ServiceRoles.Admin"/> manage
    /// them; <see cref="ApiNativeBadge"/> gets their programs. A call waits for the disk and for the ones before it. <see cref="Status.WouldBlock"/> until
    /// it has its key.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IPackages
    {
        public const ushort Protocol = 0x0018;

        /// <summary>Init's, for <see cref="UseKey"/>.</summary>
        public const ulong InitBadge = 1;

        /// <summary>ApiNative's, which starts the apps.</summary>
        public const ulong ApiNativeBadge = 2;

        /// <summary>Deploy's, which passes on what a developer's machine sends: <see cref="BeginDeploy"/> and what follows it, and nothing else.</summary>
        public const ulong DeployBadge = 3;

        /// <summary>The longest package that can be deployed.</summary>
        public const ulong MaxDeployBytes = 32 * 1024 * 1024;

        /// <summary>The most bytes of one <see cref="DeployPart"/>.</summary>
        public const int MaxPartBytes = 512;

        /// <summary>
        /// Installs the package in <paramref name="file"/>, an open file of <see cref="IFileSystem"/> that may be read, or updates the app that it is a
        /// newer version of; what was there before stays for <see cref="Rollback"/>. The caller closes the file. After anything but Ok
        /// everything is as it was, and <paramref name="problem"/> says why: <see cref="Status.InvalidArgument"/> for what is no package or not the
        /// signed one, <see cref="Status.MissingRights"/> for one that the build key did not sign, <see cref="Status.AlreadyExists"/> when this version
        /// or a newer one is there, <see cref="Status.NotImplemented"/> for one that is not for this system, and what the disk says.
        /// </summary>
        [IpcMethod(1)]
        Status Install(Endpoint file, out string name, out string version, out string problem);

        /// <summary>Makes the version before the current one current, and the other way round. <see cref="Status.NotFound"/> when there is none.</summary>
        [IpcMethod(2)]
        Status Rollback(string name, out string version);

        /// <summary>Removes the app and, with <paramref name="withData"/>, its directory in <c>/Data</c>.</summary>
        [IpcMethod(3)]
        Status Uninstall(string name, bool withData);

        /// <summary>
        /// The app at <paramref name="index"/>, with its version and the one before it (empty for none), each as people see it, so with the mark of a debug build (#200); <see cref="Status.NotFound"/> past the last.
        /// </summary>
        [IpcMethod(4)]
        Status At(uint index, out string name, out string version, out string previous);

        /// <summary>
        /// ApiNative: the current version's program, a ustar archive as <c>IProcessService.PrepareInstalled</c> takes it. Its signature is
        /// for Process to check.
        /// </summary>
        [IpcMethod(5)]
        Status Program(string name, out MemoryObject program);

        /// <summary>Init only, once: the public half of the build key as PEM, the one key whose packages are taken.</summary>
        [IpcMethod(6)]
        Status UseKey(string pem);

        /// <summary>Init only, once: Console with the prompt role, to ask the owner before anything is deployed. Without it nothing can be.</summary>
        [IpcMethod(7)]
        Status UsePrompt(Endpoint console);

        /// <summary>
        /// Deploy only, in developer mode: a package of <paramref name="length"/> bytes will come, in place of one that did not get whole. The first
        /// call asks the owner. <see cref="Status.WouldBlock"/> until they answer, and <see cref="Status.MissingRights"/> until the machine
        /// restarts if it is not a yes.
        /// </summary>
        [IpcMethod(8)]
        Status BeginDeploy(ulong length);

        /// <summary>The next bytes, at most <see cref="MaxPartBytes"/>. After anything but Ok it has to begin again.</summary>
        [IpcMethod(9)]
        Status DeployPart(ReadOnlySpan<byte> data);

        /// <summary>
        /// Installs what came, as <see cref="Install"/> does with a file and signed with the same key; but any version, so that a developer can put
        /// the same one there again.
        /// </summary>
        [IpcMethod(10)]
        Status EndDeploy(out string name, out string version, out string problem);

        /// <summary>Init only, once (#93): the image's list of authorities that are trusted for who a server is, of <paramref name="length"/> bytes, as <c>dk-roots</c> made it.</summary>
        [IpcMethod(11)]
        Status UseRoots(MemoryObject list, uint length);

        /// <summary>
        /// Init only, once, after <see cref="UseKey"/> (#228): the names of the system's own programs, each with a line end, of <paramref name="length"/> bytes together. No app is
        /// installed under one of them.
        /// </summary>
        [IpcMethod(22)]
        Status ReserveNames(MemoryObject list, uint length);

        /// <summary>
        /// ApiNative, and those with <see cref="ServiceRoles.Admin"/> (#93): the authority at <paramref name="index"/> of those that are trusted by one name; <see cref="Status.NotFound"/>
        /// past the last. Anything else means that it is not known who is trusted, so nobody is.
        /// </summary>
        /// <param name="subjectHash">The SHA-256 of the name as certificates have it.</param>
        /// <param name="key">Its SubjectPublicKeyInfo.</param>
        /// <param name="notAfter">Until when it is trusted, in seconds since 1970.</param>
        /// <param name="lastIssue">The latest beginning of a server's certificate under it that is believed.</param>
        [IpcMethod(12)]
        Status TrustedRoot(ReadOnlySpan<byte> subjectHash, uint index, out byte[] key, out ulong notAfter, out ulong lastIssue);

        /// <summary>The authority at <paramref name="index"/>, trusted or not, those that the owner added first; <see cref="Status.NotFound"/> past the last.</summary>
        /// <param name="fingerprint">The SHA-256 of its certificate, in hexadecimal.</param>
        [IpcMethod(13)]
        Status RootAt(uint index, out string name, out string fingerprint, out bool isAdded, out bool isTrusted);

        /// <summary>
        /// Trusts the authority whose certificate is in <paramref name="file"/>, an open file as for <see cref="Install"/>. The caller closes it. After anything but Ok
        /// <paramref name="problem"/> says why not.
        /// </summary>
        [IpcMethod(14)]
        Status AddRoot(Endpoint file, out string name, out string problem);

        /// <summary>
        /// Takes the trust from an authority, or gives it back. One that was added is gone then. <see cref="Status.AlreadyExists"/> when it is so, and
        /// <see cref="Status.NotFound"/> unless <paramref name="fingerprint"/>, 8 digits or more, is the start of exactly one's.
        /// </summary>
        [IpcMethod(15)]
        Status SetRootTrusted(string fingerprint, bool isTrusted, out string name);

        /// <summary>The longest index of a repository.</summary>
        public const ulong MaxIndexBytes = 256 * 1024;

        /// <summary>
        /// The repository at <paramref name="index"/> of those that the owner added (#92); <see cref="Status.NotFound"/> past the last. This and what follows are for
        /// <see cref="ServiceRoles.Admin"/>. <see cref="Status.DeviceError"/> when the list is there and cannot be read.
        /// </summary>
        /// <param name="name">What its index said; empty until there was one.</param>
        [IpcMethod(16)]
        Status RepositoryAt(uint index, out string address, out string name);

        /// <summary>Adds the repository at <paramref name="address"/>, a directory over HTTPS. <paramref name="added"/> is how it is kept.</summary>
        [IpcMethod(17)]
        Status AddRepository(string address, out string added);

        [IpcMethod(18)]
        Status RemoveRepository(string address);

        /// <summary>
        /// Takes the index in <paramref name="file"/>, an open file as for <see cref="Install"/>, for that of the repository at <paramref name="address"/>, in place of the
        /// one before it. Not after anything but Ok, and <paramref name="problem"/> says why: the build key did not sign it, it has expired, it is older than one that was
        /// here before, or it is another repository's.
        /// </summary>
        /// <param name="unixSeconds">What time it is; 0 when nobody knows, and then no index is taken.</param>
        [IpcMethod(19)]
        Status UseIndex(string address, Endpoint file, ulong unixSeconds, out string name, out string problem);

        /// <summary>The package at <paramref name="index"/> of the index in use, each in its newest version; <see cref="Status.NotFound"/> past the last.</summary>
        /// <param name="file">Its name beside the index.</param>
        /// <param name="installed">The version that is installed; empty for none.</param>
        [IpcMethod(20)]
        Status OfferedAt(uint index, out bool isDriver, out string name, out string version, out string file, out ulong length, out string installed, out PackageStanding standing);

        /// <summary>
        /// The version of the system that the machine starts next, and of the one that <see cref="RollbackSystem"/> goes back to (#166). Empty for the one that the disk was first
        /// written with. This and what follows are for <see cref="ServiceRoles.Admin"/>; <see cref="Status.NotImplemented"/> on a machine that does not start from the system volume.
        /// A newer one comes with <see cref="Install"/>, which for a system says that the one before the current is gone when it fails after the package was found whole.
        /// </summary>
        [IpcMethod(23)]
        Status SystemVersions(out string version, out bool hasPrevious, out string previous);

        /// <summary>The system before the current one starts next, and the other way round. <see cref="Status.NotFound"/> when there is none.</summary>
        [IpcMethod(24)]
        Status RollbackSystem(out string version);

        /// <summary>As <see cref="Install"/>, but only the package that the index in use has by this name and version.</summary>
        [IpcMethod(21)]
        Status InstallOffered(bool isDriver, string name, string version, Endpoint file, out string problem);
    }
}
