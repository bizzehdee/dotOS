#nullable enable
using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Interfaces;
using DotKernel.Ipc;

namespace DotKernel.PowerSubsystem
{
    /// <summary>
    /// Follows the power buttons and thermal zones that drivers publish (#67). Their sessions end when a driver is restarted, so what is not open
    /// is asked for again at each <see cref="Look"/>.
    /// </summary>
    internal sealed class FirmwareWatcher
    {
        private const string ButtonPrefix = "acpi-button.";
        private const string ZonePrefix = "acpi-thermal.";
        private const int MaxOfEach = 8;

        private readonly PowerService _power;
        private readonly Func<string, Endpoint> _open;
        private readonly Func<Endpoint, IButton> _button;
        private readonly Func<Endpoint, IThermalZone> _zone;
        private readonly Func<Notification> _signaller;
        private readonly Action<Endpoint> _close;
        private readonly Action<string> _log;
        private readonly List<Followed> _followed = new List<Followed>();

        /// <param name="open">A session with the published device of that name; an invalid one when there is none.</param>
        /// <param name="button">What talks to a button over such a session, and <paramref name="zone"/> to a thermal zone.</param>
        /// <param name="signaller">A capability to signal what wakes the caller of <see cref="Look"/>.</param>
        /// <param name="close">Ends a session.</param>
        public FirmwareWatcher(PowerService power, Func<string, Endpoint> open, Func<Endpoint, IButton> button, Func<Endpoint, IThermalZone> zone, Func<Notification> signaller, Action<Endpoint> close, Action<string> log)
        {
            _power = power;
            _open = open;
            _button = button;
            _zone = zone;
            _signaller = signaller;
            _close = close;
            _log = log;
            for (var i = 0; i < MaxOfEach; i++)
            {
                _followed.Add(new Followed(ButtonPrefix + i, true));
                _followed.Add(new Followed(ZonePrefix + i, false));
            }
        }

        public void Look()
        {
            foreach (var each in _followed)
            {
                var isNew = !each.Session.IsValid;
                if (isNew)
                {
                    each.Session = _open(each.Name);
                    if (!each.Session.IsValid)
                        continue;
                    // Before it is read, so that no change falls between the two.
                    var signaller = _signaller();
                    var watched = each.IsButton ? _button(each.Session).Watch(signaller) : _zone(each.Session).Watch(signaller);
                    signaller.Close();
                    if (watched != Status.Ok)
                    {
                        Forget(each);
                        continue;
                    }
                }

                var status = each.IsButton ? ReadButton(each, isNew) : ReadZone(each, isNew);
                if (status is not (Status.Ok or Status.WouldBlock))
                    Forget(each);
            }
        }

        private Status ReadButton(Followed button, bool isNew)
        {
            var status = _button(button.Session).Read(out var kind, out var presses, out _);
            if (status != Status.Ok || kind != ButtonKind.Power)
                return kind == ButtonKind.Power ? status : Status.Ok;
            // The count starts with the driver. What was pressed before anybody followed the button is not a wish to stop now.
            if (isNew)
                _log("follows " + button.Name);
            else if (presses != button.Presses)
                _power.ButtonPressed();
            button.Presses = presses;
            return Status.Ok;
        }

        private Status ReadZone(Followed zone, bool isNew)
        {
            if (isNew)
                _log("follows " + zone.Name);
            var status = _zone(zone.Session).Read(out var state, out _, out _, out _, out _, out _);
            if (status == Status.Ok && state == ThermalState.Critical)
                _power.BecameCritical(zone.Name);
            return status;
        }

        private void Forget(Followed each)
        {
            _close(each.Session);
            each.Session = default;
            each.Presses = 0;
        }

        private sealed class Followed
        {
            public Followed(string name, bool isButton)
            {
                Name = name;
                IsButton = isButton;
            }

            public string Name { get; }

            public bool IsButton { get; }

            public Endpoint Session { get; set; }

            public uint Presses { get; set; }
        }
    }
}
