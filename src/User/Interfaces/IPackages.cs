using System;
using DotKernel.Abi;
using DotKernel.Ipc;

namespace DotKernel.Interfaces
{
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
        /// The app at <paramref name="index"/>, with its version and the one before it (empty for none); <see cref="Status.NotFound"/> past the last.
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
    }
}
