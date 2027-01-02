#nullable enable
using System.Collections.Generic;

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

    /// <summary>
    /// The settings that a component declares (#60), in manifest text: every <c>config.&lt;key&gt; = int|bool|string &lt;default&gt;</c> line is one, every other line ignored, so a whole
    /// manifest can be passed. The analyzers have this file too, and check an app's settings with it as it is built (#201). Pure: tested on the host.
    /// </summary>
    internal static class SettingSchema
    {
        private const int MaxSettings = 64;
        private const int MaxValue = 256;

        public static bool TryParse(string schema, out List<Setting> settings, out string error)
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

        public static bool Valid(SettingType type, string value)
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
        public static bool ValidKey(string key)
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

        public static string TypeName(SettingType type) => type == SettingType.Int ? "int" : type == SettingType.Bool ? "bool" : "string";

        private static bool Fail(string text, out string error)
        {
            error = text;
            return false;
        }
    }
}
