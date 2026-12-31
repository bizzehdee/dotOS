#nullable enable
using System;
using System.Collections.Generic;
using DotOS.AcpiSubsystem.Aml;
using DotOS.AcpiSubsystem.Devices;

namespace DotOS.AcpiSubsystem.Events
{
    /// <summary>
    /// The events behind the ACPI interrupt (#66; ACPI 6.x, "Fixed Hardware Registers" and "General-Purpose Event Handling"): the
    /// fixed buttons, and the general-purpose events with their methods <c>\_GPE._Lxx</c> and <c>_Exx</c>. <see cref="Collect"/>
    /// quiets what is pending so that the line can be acknowledged; <see cref="Run"/> then takes the time that methods take.
    /// </summary>
    internal sealed class PlatformEvents
    {
        /// <summary>One that comes more often than this in a second never stops, and is turned off.</summary>
        public const int MostInASecond = 1000;

        private const ulong Second = 1_000_000_000;
        private const ulong EnableNanoseconds = 3 * Second;

        private const ulong PowerButton = 1 << 8;
        private const ulong SleepButton = 1 << 9;
        private const ulong IsEnabled = 1 << 0;
        private const ulong LockGiven = 1 << 2;
        private const int EventsInRegister = 8;
        private const int WordBytes = 2;

        // A button's device can wake the machine, but its event also tells of presses while it runs.
        private static readonly string[] s_buttons = { "PNP0C0C", "PNP0C0D", "PNP0C0E" };

        private readonly AmlInterpreter _interpreter;
        private readonly IAmlHost _host;
        private readonly AmlAccessor _access;
        private readonly FixedHardware _hardware;
        private readonly Action<string> _log;
        private readonly List<Register> _registers = new List<Register>();
        private readonly List<General> _events = new List<General>();
        private readonly List<General> _pending = new List<General>();
        private ulong _fixed;
        private int _tables;
        private bool _isSuspended;

        public PlatformEvents(AmlInterpreter interpreter, IAmlHost host, AmlAccessor access, FixedHardware hardware, Action<string> log)
        {
            _interpreter = interpreter;
            _host = host;
            _access = access;
            _hardware = hardware;
            _log = log;
            AddRegisters(hardware.General0, 0);
            AddRegisters(hardware.General1, hardware.General1Base);
        }

        /// <summary>A press of the fixed power button (true) or sleep button.</summary>
        public Action<bool>? Pressed { get; set; }

        public int Count => _events.Count;

        /// <summary>
        /// Takes the hardware over from the firmware and turns on the events that have a method. False when the firmware does not
        /// let go of it.
        /// </summary>
        public bool TryStart()
        {
            if (!TryEnable())
                return false;
            foreach (var register in _registers)
                Write(register.Space, register.Enable, 1, 0);
            _fixed = (_hardware.HasPowerButton ? PowerButton : 0) | (_hardware.HasSleepButton ? SleepButton : 0);
            ListenToButtons();
            FindMethods();
            return true;
        }

        /// <summary>Before the machine sleeps (#109): only the buttons are left on, which can wake it.</summary>
        public void Suspend()
        {
            _isSuspended = true;
            foreach (var register in _registers)
                Write(register.Space, register.Enable, 1, 0);
        }

        /// <summary>After it. The press that woke the machine is nobody's request. False when the firmware does not let go of the hardware again.</summary>
        public bool TryResume()
        {
            var isOurs = TryEnable();
            ListenToButtons();
            foreach (var register in _registers)
                Write(register.Space, register.Enable, 1, register.Enabled);
            _isSuspended = false;
            return isOurs;
        }

        private void ListenToButtons()
        {
            // Presses from before nobody waits for.
            WriteWord(_hardware.EventA, 0, _fixed);
            WriteWord(_hardware.EventB, 0, _fixed);
            WriteWord(_hardware.EventA, _hardware.EventA.Bytes / 2, _fixed);
            WriteWord(_hardware.EventB, _hardware.EventB.Bytes / 2, _fixed);
        }

        /// <summary>Has event <paramref name="number"/>, the Embedded Controller's, call <paramref name="handle"/>. False when there is no such event.</summary>
        public bool TryAdd(int number, Action handle)
        {
            foreach (var known in _events)
            {
                if (known.Number == number)
                    return false;
            }

            return TryAdd(number, isLevel: false, null, handle);
        }

        /// <summary>Notes each pending event and turns it off until it is dealt with.</summary>
        public void Collect()
        {
            var pressed = (ReadWord(_hardware.EventA) | ReadWord(_hardware.EventB)) & _fixed;
            if (pressed != 0)
            {
                WriteWord(_hardware.EventA, 0, pressed);
                WriteWord(_hardware.EventB, 0, pressed);
                if ((pressed & PowerButton) != 0 && !_isSuspended)
                    Pressed?.Invoke(true);
                if ((pressed & SleepButton) != 0 && !_isSuspended)
                    Pressed?.Invoke(false);
            }

            foreach (var register in _registers)
            {
                var pending = register.Enabled == 0 || _isSuspended ? 0 : (byte)(Read(register.Space, register.Status, 1) & register.Enabled);
                if (pending == 0)
                    continue;
                register.Enabled &= (byte)~pending;
                Write(register.Space, register.Enable, 1, register.Enabled);
                foreach (var one in _events)
                {
                    if (one.Register != register || (pending & one.Bit) == 0)
                        continue;
                    // An edge is cleared first, so that the next one is not lost; a level would still be there.
                    if (!one.IsLevel)
                        Write(register.Space, register.Status, 1, one.Bit);
                    _pending.Add(one);
                }
            }
        }

        /// <summary>Runs the methods of what was collected, and turns each event on again.</summary>
        public void Run()
        {
            foreach (var one in _pending)
            {
                if (one.Handle != null)
                    one.Handle();
                else
                    Evaluate(one.Method!);
                if (one.IsLevel)
                    Write(one.Register.Space, one.Register.Status, 1, one.Bit);
                if (one.Method is { IsRemoved: true } || IsStorm(one))
                    continue;
                TurnOn(one);
            }

            _pending.Clear();
            // A method may have loaded a table with events of its own.
            if (_tables != _interpreter.TableCount)
                FindMethods();
        }

        /// <summary>Tells the firmware that the global lock it waits for is free.</summary>
        public void TellLockGiven()
        {
            foreach (var control in new[] { _hardware.ControlA, _hardware.ControlB })
                WriteWord(control, 0, ReadWord(control) | LockGiven);
        }

        private bool TryEnable()
        {
            if (_hardware.SmiCommand == 0 || _hardware.EnableValue == 0 || (ReadWord(_hardware.ControlA) & IsEnabled) != 0)
                return true;
            Write(AmlSpace.SystemIo, _hardware.SmiCommand, 1, _hardware.EnableValue);
            var start = _host.Nanoseconds;
            while ((ReadWord(_hardware.ControlA) & IsEnabled) == 0)
            {
                if (_host.Nanoseconds - start > EnableNanoseconds)
                    return false;
                _host.Sleep(1);
            }

            return true;
        }

        private void FindMethods()
        {
            _tables = _interpreter.TableCount;
            var scope = _interpreter.Find("\\_GPE");
            var waking = WakingEvents();
            for (var i = 0; scope != null && i < scope.ChildCount; i++)
            {
                var method = scope.Child(i);
                var name = AmlPath.Text(method.Name);
                if (!(method.Object is AmlMethod) || name[0] != '_' || !(name[1] is 'L' or 'E') || !TryHex(name[2], out var high) || !TryHex(name[3], out var low))
                    continue;
                var number = high << 4 | low;
                var isKnown = waking.Contains(number);
                foreach (var known in _events)
                    isKnown |= known.Number == number;
                if (!isKnown && !TryAdd(number, name[1] == 'L', method, null))
                    _log("the platform has no event for " + method);
            }
        }

        // The events that _PRW names are for waking the machine from sleep (ACPI 6.x, "_PRW").
        private List<int> WakingEvents()
        {
            var waking = new List<int>();
            var reader = new DeviceReader(_interpreter);
            var nodes = new List<AmlNode> { _interpreter.Names.Root };
            for (var at = 0; at < nodes.Count; at++)
            {
                for (var i = 0; i < nodes[at].ChildCount; i++)
                {
                    if (nodes[at].Child(i).AliasOf == null && nodes[at].Child(i).Object is AmlScopeObject)
                        nodes.Add(nodes[at].Child(i));
                }

                if (nodes[at].Find("_PRW") == null || IsButton(reader.Ids(nodes[at])))
                    continue;
                if (reader.Evaluate(nodes[at], "_PRW") is AmlPackage { Elements: { Length: > 0 } } package
                    && _interpreter.Element(package, 0).Value is AmlInteger { Value: <= byte.MaxValue } number)
                    waking.Add((int)number.Value);
            }

            return waking;
        }

        private static bool IsButton(List<string> ids)
        {
            foreach (var button in s_buttons)
            {
                if (ids.Contains(button))
                    return true;
            }

            return false;
        }

        private bool TryAdd(int number, bool isLevel, AmlNode? method, Action? handle)
        {
            foreach (var register in _registers)
            {
                if (number < register.First || number >= register.First + EventsInRegister)
                    continue;
                var one = new General(number, register, (byte)(1 << (number - register.First)), isLevel, method, handle);
                _events.Add(one);
                TurnOn(one);
                return true;
            }

            return false;
        }

        private void TurnOn(General one)
        {
            one.Register.Enabled |= one.Bit;
            Write(one.Register.Space, one.Register.Enable, 1, one.Register.Enabled);
        }

        private void Evaluate(AmlNode method)
        {
            var result = _interpreter.Evaluate(method);
            if (result.Error != AmlError.None)
                _host.LoadProblem(result.Error, result.Where.Length == 0 ? method.ToString() : result.Where);
        }

        private bool IsStorm(General one)
        {
            var now = _host.Nanoseconds;
            if (now - one.Since >= Second)
            {
                one.Since = now;
                one.Times = 0;
            }

            if (++one.Times <= MostInASecond)
                return false;
            _log("event " + one.Number.ToString() + " does not stop and is turned off");
            return true;
        }

        private void AddRegisters(EventBlock block, int first)
        {
            var count = block.Bytes / 2;
            for (var i = 0; i < count; i++)
                _registers.Add(new Register(block.Space, block.Address + (ulong)i, block.Address + (ulong)(count + i), first + i * EventsInRegister));
        }

        private ulong ReadWord(EventBlock block) => block.Exists ? Read(block.Space, block.Address, WordBytes) : 0;

        private void WriteWord(EventBlock block, int offset, ulong value)
        {
            if (block.Exists)
                Write(block.Space, block.Address + (ulong)offset, WordBytes, value);
        }

        private ulong Read(AmlSpace space, ulong address, int bytes)
        {
            ulong value = 0;
            return _access(space, address, bytes, false, ref value) == AmlAccess.Done ? value : 0;
        }

        private void Write(AmlSpace space, ulong address, int bytes, ulong value) => _access(space, address, bytes, true, ref value);

        private static bool TryHex(char digit, out int value)
        {
            value = digit is >= '0' and <= '9' ? digit - '0' : digit is >= 'A' and <= 'F' ? digit - 'A' + 10 : -1;
            return value >= 0;
        }

        // Eight events: a status byte, where writing a one clears, and an enable byte.
        private sealed class Register
        {
            public Register(AmlSpace space, ulong status, ulong enable, int first)
            {
                Space = space;
                Status = status;
                Enable = enable;
                First = first;
            }

            public AmlSpace Space { get; }

            public ulong Status { get; }

            public ulong Enable { get; }

            public int First { get; }

            public byte Enabled { get; set; }
        }

        private sealed class General
        {
            public General(int number, Register register, byte bit, bool isLevel, AmlNode? method, Action? handle)
            {
                Number = number;
                Register = register;
                Bit = bit;
                IsLevel = isLevel;
                Method = method;
                Handle = handle;
            }

            public int Number { get; }

            public Register Register { get; }

            public byte Bit { get; }

            public bool IsLevel { get; }

            public AmlNode? Method { get; }

            public Action? Handle { get; }

            public ulong Since { get; set; }

            public int Times { get; set; }
        }
    }
}
