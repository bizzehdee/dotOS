using DotOS.Abi;
using DotOS.Ipc;

namespace DotOS.Interfaces
{
    /// <summary>
    /// The Config subsystem (#60, #78, plan §14.2): each component's section holds the typed settings its manifest
    /// declares (<c>config.&lt;key&gt; = int|bool|string &lt;default&gt;</c>), with overrides, which are kept on the system volume. A section is
    /// minted by the component's supervisor, under its prefix, as Log's writers are.
    /// </summary>
    [IpcInterface(Protocol = Protocol)]
    public interface IConfig
    {
        public const ushort Protocol = 0x000C;

        /// <summary>
        /// Delegator (<see cref="LogBadges"/>' delegator bits): a section for <paramref name="name"/>, under the caller's prefix,
        /// with the settings <paramref name="schema"/> declares (manifest lines; others are ignored). Minting a name again
        /// gives the same section.
        /// </summary>
        [IpcMethod(1)]
        Status Section(string name, string schema, out Endpoint section);

        /// <summary>Section: the setting's value, the override or the default, as text.</summary>
        [IpcMethod(2)]
        Status Get(string key, out string value);

        /// <summary>Section: overrides the setting, which must parse as its type; watchers are signalled.</summary>
        [IpcMethod(3)]
        Status Set(string key, string value);

        /// <summary>Section: bit 1 of <paramref name="ready"/> is signalled after each change to the section.</summary>
        [IpcMethod(4)]
        Status Watch(Notification ready);

        /// <summary>Init (the system delegator): overrides a setting in any section. Settings (<see cref="LogBadges.OwnerSettings"/>, #99): one of <see cref="OwnerSettings"/>.</summary>
        [IpcMethod(5)]
        Status SetFor(string section, string key, string value);

        /// <summary>
        /// Init (the system delegator, #78): signals bit 1 of <paramref name="done"/> when all that was set is on disk, or cannot be
        /// brought there. Nothing after that is written: the system is about to stop.
        /// Until then a setting is in effect at once, and on disk shortly after.
        /// </summary>
        [IpcMethod(6)]
        Status Finish(Notification done);

        /// <summary>Section (#98): whether what was set earlier has been read from the disk. Until then <see cref="Get"/> gives defaults.</summary>
        [IpcMethod(7)]
        Status IsLoaded(out bool isLoaded);

        /// <summary>Who may use <see cref="SetFor"/> for a setting may read it.</summary>
        [IpcMethod(8)]
        Status GetFor(string section, string key, out string value);
    }
}
