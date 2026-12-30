#nullable enable
using System.Collections.Generic;
using DotOS.Interfaces;
using DotOS.Subsystems;
using DotOS.User.Runtime;

namespace DotOS.ConfigSubsystem
{
    /// <summary>A setting's type (#60).</summary>
    internal enum SettingType
    {
        Int,
        Bool,
        String,
    }

    /// <summary>One declared setting: its type, its default, and the override if any.</summary>
    internal sealed class Setting
    {
        public Setting(string key, SettingType type, string value)
        {
            Key = key;
            Type = type;
            Default = value;
        }

        public string Key { get; }

        public SettingType Type { get; }

        public string Default { get; }

        public string? Override { get; set; }

        public string Value => Override ?? Default;
    }

    /// <summary>A component's settings, under the name its supervisor minted.</summary>
    internal sealed class Section
    {
        private const int MaxKept = 64;
        private const string FirstLine = "section ";

        // What was on disk (#78) but the schema does not declare, or not with that type: another version of the component may.
        private readonly List<string[]> _kept = new List<string[]>();

        public Section(string name, List<Setting> settings)
        {
            Name = name;
            Settings = settings;
        }

        public string Name { get; }

        public List<Setting> Settings { get; private set; }

        /// <summary>What is on disk was read, or it was found that there is nothing.</summary>
        public bool IsLoaded { get; private set; }

        /// <summary>It is not on disk as it is here.</summary>
        public bool IsChanged { get; set; }

        /// <summary>The overrides as text for the disk.</summary>
        public byte[] Overrides()
        {
            var text = new ByteText().Add(FirstLine + Name).EndLine();
            foreach (var setting in Settings)
            {
                if (setting.Override != null)
                    text.Add(setting.Key + " = " + setting.Override).EndLine();
            }

            foreach (var kept in _kept)
                text.Add(kept[0] + " = " + kept[1]).EndLine();
            return text.ToArray();
        }

        /// <summary>
        /// Takes the overrides that were on disk, null for none, but not over what was set since; whether any setting is another now. The text is
        /// whole, but anybody may have written it: what is wrong in it is left out.
        /// </summary>
        public bool Load(byte[]? overrides)
        {
            IsLoaded = true;
            var lines = overrides == null ? new string[0] : ByteText.Read(overrides).Split('\n');
            if (lines.Length == 0 || lines[0] != FirstLine + Name)
                return false;
            var isOther = false;
            for (var i = 1; i < lines.Length; i++)
            {
                var equals = lines[i].IndexOf(" = ");
                if (equals < 0)
                    continue;
                var key = lines[i].Substring(0, equals);
                var value = Unescape(lines[i].Substring(equals + 3));
                if (!ConfigStore.ValidKey(key) || !ConfigStore.Valid(SettingType.String, value))
                    continue;
                isOther |= Take(key, value);
            }

            return isOther;
        }

        /// <summary>
        /// Another version of the component has these settings (#78): what was set stays wherever it fits, and is kept where it does not.
        /// </summary>
        public void Declare(List<Setting> settings)
        {
            var overrides = new List<string[]>(_kept);
            foreach (var setting in Settings)
            {
                if (setting.Override != null)
                    overrides.Add(new[] { setting.Key, setting.Override });
            }

            _kept.Clear();
            Settings = settings;
            foreach (var each in overrides)
                Take(each[0], each[1]);
        }

        // An override from before, but not over what was set since; whether the setting has another value now.
        private bool Take(string key, string value)
        {
            var setting = Find(key);
            if (setting == null || !ConfigStore.Valid(setting.Type, value))
            {
                if (_kept.Count < MaxKept)
                    _kept.Add(new[] { key, value });
                return false;
            }

            if (setting.Override != null)
                return false;
            var isOther = setting.Value != value;
            setting.Override = value;
            return isOther;
        }

        /// <summary>A new value takes the place of one that was kept.</summary>
        public void Forget(string key)
        {
            for (var i = _kept.Count - 1; i >= 0; i--)
            {
                if (_kept[i][0] == key)
                    _kept.RemoveAt(i);
            }
        }

        // A valid value has only one character that ByteText writes as two.
        private static string Unescape(string text) => text.Replace("\\\\", "\\");

        public Setting? Find(string key)
        {
            for (var i = 0; i < Settings.Count; i++)
            {
                if (Settings[i].Key == key)
                    return Settings[i];
            }

            return null;
        }
    }

    /// <summary>
    /// The Config subsystem's memory (#60): sections by name, each with the settings a schema declared. A schema is manifest
    /// text: every <c>config.&lt;key&gt; = int|bool|string &lt;default&gt;</c> line is a setting, every other line ignored, so
    /// a whole manifest can be passed. Values are checked against their type on the way in. Everything between
    /// <see cref="Enter"/> and <see cref="Exit"/>. Pure: tested on the host.
    /// </summary>
    internal sealed class ConfigStore
    {
        public const int MaxSections = 512;
        public const int MaxSettings = 64;
        public const int MaxValue = 256;

        private readonly Section?[] _sections = new Section?[MaxSections + 1];
        private int _count;
        private Lock _lock = new Lock();

        public int Count => _count;

        public void Enter() => _lock.Enter();

        public void Exit() => _lock.Exit();

        /// <summary>
        /// The section for <paramref name="name"/>, with the settings of <paramref name="schema"/>, or those it had when that has none; its number (≥ 1), or 0
        /// with <paramref name="error"/> when the caller (<paramref name="caller"/>'s badge) may not or the schema is bad.
        /// </summary>
        public ulong Mint(ulong caller, string name, string schema, out string error)
        {
            error = string.Empty;
            var prefix = LogBadges.Has(caller, LogBadges.SystemDelegator) ? "system."
                : LogBadges.Has(caller, LogBadges.AppDelegator) ? "app."
                : LogBadges.Has(caller, LogBadges.DriverDelegator) ? "driver."
                // The second is where decisions about the network were before (#91).
                : LogBadges.Has(caller, LogBadges.PermissionDelegator) ? name.StartsWith("net.") ? "net." : "permission."
                : null;
            if (prefix == null)
                return Refuse("only a delegator may mint", out error);
            if (name.Length <= prefix.Length || name.Length > 64 || !name.StartsWith(prefix))
                return Refuse("'" + name + "' is not a name under '" + prefix + "'", out error);
            if (!TryParseSchema(schema, out var settings, out error))
                return 0;
            for (var i = 1; i <= _count; i++)
            {
                if (_sections[i]!.Name != name)
                    continue;
                if (settings.Count != 0)
                    _sections[i]!.Declare(settings);
                return (ulong)(uint)i;
            }

            if (_count == MaxSections)
                return Refuse("no room for another section", out error);
            _sections[++_count] = new Section(name, settings);
            return (ulong)(uint)_count;
        }

        public Section? Get(ulong number) => number == 0 || number > (ulong)_count ? null : _sections[number];

        public Section? Named(string name)
        {
            for (var i = 1; i <= _count; i++)
            {
                if (_sections[i]!.Name == name)
                    return _sections[i];
            }

            return null;
        }

        /// <summary>Sets <paramref name="key"/> in <paramref name="section"/> when <paramref name="value"/> parses as its type.</summary>
        public static bool TrySet(Section section, string key, string value, out string error)
        {
            error = string.Empty;
            var setting = section.Find(key);
            if (setting == null)
                return Fail("no setting '" + key + "'", out error);
            if (!Valid(setting.Type, value))
                return Fail("'" + value + "' is not a " + TypeName(setting.Type), out error);
            setting.Override = value;
            section.Forget(key);
            section.IsChanged = true;
            return true;
        }

        public static bool TryParseSchema(string schema, out List<Setting> settings, out string error)
        {
            settings = new List<Setting>();
            error = string.Empty;
            var lines = schema.Split('\n');
            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n].Trim();
                if (!line.StartsWith("config."))
                    continue;
                var equals = line.IndexOf('=');
                if (equals < 0)
                    return Fail("line " + (n + 1).ToString() + " is not 'config.<key> = <type> <default>'", out error);
                var key = line.Substring(7, equals - 7).Trim();
                var rest = line.Substring(equals + 1).Trim();
                var space = rest.IndexOf(' ');
                var typeText = space < 0 ? rest : rest.Substring(0, space);
                var value = space < 0 ? string.Empty : rest.Substring(space + 1).Trim();
                var type = typeText == "int" ? SettingType.Int : typeText == "bool" ? SettingType.Bool : typeText == "string" ? SettingType.String : (SettingType)(-1);
                if (!ValidKey(key))
                    return Fail("a bad setting name '" + key + "'", out error);
                if ((int)type < 0)
                    return Fail("an unknown type '" + typeText + "' for " + key, out error);
                if (!Valid(type, value))
                    return Fail("the default '" + value + "' of " + key + " is not a " + TypeName(type), out error);
                for (var i = 0; i < settings.Count; i++)
                {
                    if (settings[i].Key == key)
                        return Fail("'" + key + "' is declared twice", out error);
                }

                if (settings.Count == MaxSettings)
                    return Fail("more than " + MaxSettings.ToString() + " settings", out error);
                settings.Add(new Setting(key, type, value));
            }

            return true;
        }

        internal static bool Valid(SettingType type, string value)
        {
            if (value.Length > MaxValue)
                return false;
            switch (type)
            {
                case SettingType.Bool:
                    return value == "true" || value == "false";
                case SettingType.Int:
                    if (value.Length == 0 || value.Length > 19)
                        return false;
                    for (var i = 0; i < value.Length; i++)
                    {
                        if (!((value[i] >= '0' && value[i] <= '9') || (i == 0 && value[i] == '-' && value.Length > 1)))
                            return false;
                    }

                    return true;
                default:
                    for (var i = 0; i < value.Length; i++)
                    {
                        if (value[i] < 0x20 || value[i] > 0x7E)
                            return false;
                    }

                    return true;
            }
        }

        // 1-32 of a-z, 0-9, '-' and '_'.
        internal static bool ValidKey(string key)
        {
            if (key.Length == 0 || key.Length > 32)
                return false;
            for (var i = 0; i < key.Length; i++)
            {
                var c = key[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_'))
                    return false;
            }

            return true;
        }

        private static string TypeName(SettingType type) => type == SettingType.Int ? "int" : type == SettingType.Bool ? "bool" : "string";

        private static bool Fail(string text, out string error)
        {
            error = text;
            return false;
        }

        private static ulong Refuse(string text, out string error)
        {
            error = text;
            return 0;
        }
    }
}
