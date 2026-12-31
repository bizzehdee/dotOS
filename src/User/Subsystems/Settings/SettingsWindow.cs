#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;
using DotOS.Gui;
using DotOS.Interfaces;
using DotOS.Subsystems;

namespace DotOS.SettingsSubsystem
{
    /// <summary>The window of Settings (#99). Each choice counts at once. Tested on the host.</summary>
    internal sealed class SettingsWindow
    {
        private const int Width = 620;
        private const int Height = 440;

        private readonly IConfig _config;
        private readonly AppRights _rights;
        private readonly ListBox _apps = new ListBox(8);
        private readonly ListBox _permissions = new ListBox(8);
        private readonly Label _message = new Label(" ") { Wraps = true };
        private readonly List<AppPermissions> _shown = new List<AppPermissions>();
        private string _listening = string.Empty;

        private SettingsWindow(GuiWindow window, IConfig config, AppRights rights)
        {
            Window = window;
            _config = config;
            _rights = rights;
            var choices = new Grid(false, true)
                .Add(new Label("Keyboard")).Add(Choice(OwnerSettings.Input, OwnerSettings.Keymap, new[] { "us", "uk" }, new[] { "US", "UK" }))
                .Add(new Label("Mouse speed"))
                .Add(Choice(OwnerSettings.Input, OwnerSettings.PointerSpeed, new[] { "50", "100", "150", "200", "300" }, new[] { "50 %", "100 %", "150 %", "200 %", "300 %" }))
                .Add(new Label("Lock the screen after"))
                .Add(Choice(OwnerSettings.Display, OwnerSettings.LockMinutes, new[] { "1", "5", "10", "30", "0" }, new[] { "1 min", "5 min", "10 min", "30 min", "Never" }))
                .Add(new Label("Power"))
                .Add(Choice(OwnerSettings.Power, OwnerSettings.Profile, new[] { "saver", "balanced", "performance" }, new[] { "Save power", "Balanced", "Performance" }));
            _apps.SelectionChanged = ShowPermissions;
            var lists = Stack.Across().Add(_apps, fills: true).Add(_permissions, fills: true);
            var decisions = Stack.Across().Add(new Button("Allow", () => Decide(PermissionState.Allowed))).Add(new Button("Refuse", () => Decide(PermissionState.Refused)))
                .Add(new Button("As at first", () => Decide(PermissionState.NotDecided))).Add(new Button("Look again", ShowApps));
            var all = Stack.Down().Add(choices).Add(new Label("What each app may do")).Add(lists, fills: true).Add(decisions).Add(_message);
            all.Padding = -1;
            window.Content = all;
            ShowApps();
        }

        public GuiWindow Window { get; }

        /// <summary>What is written below everything.</summary>
        public string Message => _message.Text;

        /// <param name="theme">As for <see cref="GuiWindow.Open"/>.</param>
        public static Status Open(IConfig config, AppRights rights, Theme? theme, out SettingsWindow? opened)
        {
            var status = GuiWindow.Open("Settings", Width, Height, out var window, theme);
            opened = status == Status.Ok ? new SettingsWindow(window, config, rights) : null;
            return status;
        }

        // One button for each value. None is on when it is something else, as the shell or a file can have it.
        private Widget Choice(string section, string key, string[] values, string[] texts)
        {
            var row = Stack.Across();
            var buttons = new Button[values.Length];
            var status = _config.GetFor(section, key, out var now);
            for (var i = 0; i < values.Length; i++)
            {
                var value = values[i];
                var button = new Button(texts[i]) { IsOn = status == Status.Ok && value == now, IsEnabled = status == Status.Ok };
                button.Clicked = () =>
                {
                    var set = _config.SetFor(section, key, value);
                    if (set != Status.Ok)
                    {
                        _message.Text = "That could not be changed (" + ((ulong)set).ToString() + ").";
                        return;
                    }

                    foreach (var each in buttons)
                        each.IsOn = each == button;
                    _message.Text = " ";
                };
                buttons[i] = button;
                row.Add(button);
            }

            return row;
        }

        private void ShowApps()
        {
            var selected = _apps.Selected;
            var names = _rights.Names();
            names.Sort();
            _apps.Set(names);
            _apps.SelectedIndex = Math.Max(names.Count == 0 ? -1 : 0, selected == null ? -1 : names.IndexOf(selected));
            _message.Text = names.Count == 0 ? "No app runs or is installed." : " ";
            ShowPermissions();
        }

        private void ShowPermissions()
        {
            var at = _permissions.SelectedIndex;
            _shown.Clear();
            var lines = new List<string>();
            var app = _apps.Selected;
            var declared = AppPermissions.None;
            var status = app == null ? Status.NotFound : _rights.Declared(app, out declared, out _listening);
            for (var i = 0; app != null && status == Status.Ok && i < PermissionList.Count; i++)
            {
                var permission = PermissionList.At(i);
                if ((declared & permission) == 0)
                    continue;
                _shown.Add(permission);
                // The answer first: a long line loses its end.
                lines.Add(_rights.StateText(app, permission, _listening) + ": " + PermissionList.TextAt(i));
            }

            _permissions.Set(lines);
            _permissions.SelectedIndex = Math.Min(lines.Count - 1, Math.Max(0, at));
            if (app != null && status != Status.Ok)
                _message.Text = "What " + app + " asks for cannot be read.";
            else if (app != null)
                _message.Text = lines.Count == 0 ? app + " asks for nothing." : " ";
        }

        private void Decide(PermissionState state)
        {
            if (_apps.Selected is not { } app || _permissions.SelectedIndex < 0)
                return;
            var status = _rights.Decide(app, _shown[_permissions.SelectedIndex], _listening, state);
            ShowPermissions();
            if (status != Status.Ok)
                _message.Text = "That could not be kept, and is forgotten when the system stops (" + ((ulong)status).ToString() + ").";
        }
    }
}
