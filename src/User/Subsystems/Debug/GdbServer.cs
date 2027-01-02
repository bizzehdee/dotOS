#nullable enable
using System;
using System.Collections.Generic;
using DotOS.Abi;

namespace DotOS.DebugSubsystem
{
    /// <summary>
    /// GDB's remote serial protocol (#61; the GDB manual's appendix "Remote Protocol"), enough for <c>target extended-remote</c>:
    /// list apps, attach, read and write threads' registers and memory (#195), breakpoints, stop, go on and step by thread, detach.
    /// <c>monitor start</c> starts an app and <c>kill</c> ends one (#204). Watchpoints and GDB's own way to start a program are not there: GDB gets an error, or the empty reply that means "unsupported". Pure: the
    /// caller feeds it bytes and sends what it writes.
    /// </summary>
    internal sealed class GdbServer
    {
        public const int SignalInterrupt = 2;
        public const int SignalTrap = 5;
        public const int SignalIllegal = 4;
        public const int SignalSegment = 11;

        private const string Ok = "OK";
        private const string Unsupported = "";
        private const string Error = "E01";
        private const string NotAllowed = "E02";
        private const string LogQuery = "qDotOS.Log:";
        private const int MaxMemoryBytes = 512;
        private const ulong PageBytes = 4096;
        private const string Usage = "commands: enable (developer mode, which the owner of the machine is asked for), apps, start NAME [arguments]\n";
        private const string StartCommand = "start ";

        private const string Off = "developer mode is off: use `monitor enable`\n";

        private readonly IDebugTarget _target;
        private readonly Action<byte[]> _send;
        private readonly RegisterLayout _layout;
        private readonly PacketReader _reader = new PacketReader();
        private byte[] _last = new byte[0];
        private bool _acknowledge = true;
        private bool _attached;
        private ulong _loadAddress;
        private bool _running;
        private ulong _thread;
        private int _signal;
        private bool _atBreakpoint;
        private bool _tellsBreakpoints;

        public GdbServer(IDebugTarget target, RegisterLayout layout, Action<byte[]> send)
        {
            _target = target;
            _layout = layout;
            _send = send;
        }

        /// <summary>Whether an app is attached and running, so its faults and its end are worth waiting for.</summary>
        public bool IsRunning => _running;

        public bool IsAttached => _attached;

        /// <summary>What came in on the line.</summary>
        public void Feed(byte[] data)
        {
            for (var i = 0; i < data.Length; i++)
            {
                switch (_reader.Feed(data[i]))
                {
                    case PacketEvent.Packet:
                        if (_acknowledge)
                            _send(new[] { (byte)'+' });
                        Handle(_reader.Packet);
                        break;
                    case PacketEvent.Damaged:
                        if (_acknowledge)
                            _send(new[] { (byte)'-' });
                        break;
                    case PacketEvent.Resend:
                        if (_acknowledge && _last.Length != 0)
                            _send(_last);
                        break;
                    case PacketEvent.Interrupt:
                        if (_running)
                        {
                            _target.Stop();
                            ReportStop(SignalInterrupt, 0, false);
                        }

                        break;
                }
            }
        }

        /// <summary>Takes in what has happened in the app, and tells GDB if it waits for that.</summary>
        public void Look()
        {
            if (_attached && _target.TakeStop(out var thread, out var signal, out var isBreakpoint) && _running)
                ReportStop(signal, thread, isBreakpoint);
        }

        /// <summary>The app has ended: with <paramref name="code"/>, or by a fault or a kill.</summary>
        public void Ended(ulong code, bool killed)
        {
            if (!_attached)
                return;
            var waiting = _running;
            Forget();
            if (waiting)
                Reply(killed ? "X" + TwoDigits(SignalSegment) : "W" + TwoDigits((byte)code));
        }

        private void Handle(string packet)
        {
            if (packet.Length == 0)
            {
                Reply(Unsupported);
                return;
            }

            // GDB's first question. The line does not tell when a GDB leaves, so this may be a new one: it starts out
            // acknowledging, and expects an app that is attached to be stopped.
            if (Is(packet, "qSupported"))
            {
                if (!_acknowledge)
                    _send(new[] { (byte)'+' });
                _acknowledge = true;
                _tellsBreakpoints = packet.Contains("swbreak+");
                if (_running)
                {
                    _target.Stop();
                    _running = false;
                    _atBreakpoint = false;
                    _signal = SignalInterrupt;
                    _thread = First();
                }
            }

            // While the app runs GDB waits for it to stop, and sends nothing but an interrupt.
            if (_running)
                return;
            switch (packet[0])
            {
                case '!':
                    Reply(Ok);
                    break;
                case '?':
                    Reply(_attached ? StopReply() : "W00");
                    break;
                case 'q':
                    Query(packet);
                    break;
                case 'Q':
                    if (packet == "QStartNoAckMode")
                    {
                        Reply(Ok);
                        _acknowledge = false;
                    }
                    else
                    {
                        Reply(Unsupported);
                    }

                    break;
                case 'H':
                    SelectThread(packet);
                    break;
                case 'T':
                    var at = 1;
                    Reply(Hex.TryParse(packet, ref at, out var alive) && Has(alive) ? Ok : Error);
                    break;
                case 'g':
                    Reply(AllRegisters());
                    break;
                case 'p':
                    Reply(OneRegister(packet));
                    break;
                case 'm':
                    Reply(Memory(packet));
                    break;
                case 'G':
                    Reply(WriteAllRegisters(packet) ? Ok : Error);
                    break;
                case 'P':
                    Reply(WriteOneRegister(packet) ? Ok : Error);
                    break;
                case 'M':
                    Reply(WriteMemory(packet) ? Ok : Error);
                    break;
                case 'Z':
                case 'z':
                    Reply(Breakpoint(packet));
                    break;
                case 'k':
                    // This one has no reply.
                    Kill();
                    break;
                case 'c':
                    Resume(new ResumePlan());
                    break;
                case 'C':
                    Resume(new ResumePlan { Deliver = IsSignal(packet, 1) ? _thread : 0 });
                    break;
                case 's':
                    Resume(new ResumePlan { Step = _thread });
                    break;
                case 'D':
                    if (_attached)
                        _target.Detach();
                    Forget();
                    Reply(Ok);
                    break;
                case 'v':
                    if (packet == "vCont?")
                        Reply("vCont;c;C;s;S");
                    else if (Is(packet, "vCont;"))
                        ResumeByThread(packet);
                    else if (Is(packet, "vKill;"))
                        Reply(Kill() ? Ok : Error);
                    else
                        Reply(Is(packet, "vAttach;") ? Attach(packet) : Unsupported);
                    break;
                default:
                    Reply(Unsupported);
                    break;
            }
        }

        private void Query(string packet)
        {
            if (Is(packet, "qSupported"))
                Reply("PacketSize=" + Hex.Number(PacketReader.MaxPacket) + ";QStartNoAckMode+;qXfer:features:read+;swbreak+;vContSupported+");
            else if (Is(packet, "qXfer:features:read:target.xml:"))
                Reply(Description(packet, "qXfer:features:read:target.xml:".Length));
            else if (packet == "qC")
                Reply(_attached ? "QC" + Hex.Number(_thread) : Unsupported);
            else if (packet == "qfThreadInfo")
                Reply(ThreadList());
            else if (packet == "qsThreadInfo")
                Reply("l");
            else if (Is(packet, "qAttached"))
                Reply("1");                     // so that leaving GDB detaches rather than kills
            else if (packet == "qOffsets")
                Reply(_attached ? Offsets() : Unsupported);
            else if (Is(packet, LogQuery))
                Reply(Log(packet));
            else if (Is(packet, "qRcmd,"))
                Command(Hex.ToText(packet.Substring("qRcmd,".Length)));
            else
                Reply(Unsupported);
        }

        // By how much to move the symbols of the program file (#189): the loader moves a program as a whole.
        private string Offsets()
        {
            var by = Hex.Number(_loadAddress);
            return "Text=" + by + ";Data=" + by + ";Bss=" + by;
        }

        // qDotOS.Log:<event>,<byte>, which is no packet of GDB's: where the next piece begins, in the same form, a semicolon and the piece as bytes.
        private string Log(string packet)
        {
            var at = LogQuery.Length;
            if (!Hex.TryParse(packet, ref at, out var number) || at == packet.Length || packet[at++] != ',' || !Hex.TryParse(packet, ref at, out var offset) || at != packet.Length)
                return Error;
            var status = LogText.Read(_target, ref number, ref offset, out var piece);
            if (status != Status.Ok)
                return status == Status.MissingRights ? NotAllowed : Error;
            var text = new char[2 * piece.Length];
            var end = 0;
            for (var i = 0; i < piece.Length; i++)
                Hex.AppendByte(text, ref end, piece[i]);
            return Hex.Number(number) + "," + Hex.Number(offset) + ";" + new string(text);
        }

        // GDB's `monitor`.
        private void Command(string? command)
        {
            if (command == "enable")
            {
                var status = _target.Enable();
                Print(status == Status.Ok ? "developer mode is on until the machine restarts\n"
                    : status == Status.WouldBlock ? "the owner is being asked on the machine's console; repeat this command for the answer\n"
                    : "developer mode was refused, and stays off until the machine restarts\n");
            }
            else if (command == "apps")
            {
                Apps();
            }
            else if (command != null && Is(command, StartCommand))
            {
                StartApp(command.Substring(StartCommand.Length));
            }
            else
            {
                Print(Usage);
            }

            Reply(Ok);
        }

        private void StartApp(string text)
        {
            var end = 0;
            while (end < text.Length && text[end] != ' ')
                end++;
            var name = text.Substring(0, end);
            var status = _target.Start(name, end == text.Length ? string.Empty : text.Substring(end + 1), out var id);
            Print(status == Status.Ok ? id + "  " + name + "\n"
                : status == Status.MissingRights ? Off
                : status == Status.NotFound ? "there is no such app\n"
                : "the app did not start: " + (ulong)status + "\n");
        }

        private bool Kill()
        {
            if (!_attached || !_target.Kill())
                return false;
            Forget();
            return true;
        }

        private void Apps()
        {
            for (uint i = 0; ; i++)
            {
                var status = _target.App(i, out var id, out var name);
                if (status == Status.Ok)
                {
                    Print(id + "  " + name + "\n");
                    continue;
                }

                if (status == Status.MissingRights)
                    Print(Off);
                else if (i == 0)
                    Print("no app is running\n");
                return;
            }
        }

        private string Attach(string packet)
        {
            var at = "vAttach;".Length;
            if (_attached || !Hex.TryParse(packet, ref at, out var id) || at != packet.Length || _target.Attach(id, out _loadAddress) != Status.Ok)
                return Error;
            _attached = true;
            var threads = _target.Threads();
            _thread = threads.Length == 0 ? 0 : threads[0];
            _signal = 0;
            _atBreakpoint = false;
            return StopReply();
        }

        // vCont;<action>[:<thread>]…: c, s, or either with a signal as C and S. The first action that fits a thread counts, and one that none
        // fits stays stopped.
        private void ResumeByThread(string packet)
        {
            var threads = _attached ? _target.Threads() : new ulong[0];
            var run = new List<ulong>();
            var plan = new ResumePlan();
            var left = new List<ulong>();
            for (var i = 0; i < threads.Length; i++)
                left.Add(threads[i]);
            var at = "vCont".Length;
            while (at < packet.Length)
            {
                if (packet[at++] != ';' || at == packet.Length)
                {
                    Reply(Error);
                    return;
                }

                var action = packet[at++];
                var steps = action == 's' || action == 'S';
                var hasSignal = action == 'C' || action == 'S';
                ulong signal = 0;
                if ((!steps && !hasSignal && action != 'c') || (hasSignal && !Hex.TryParse(packet, ref at, out signal)))
                {
                    Reply(Error);
                    return;
                }

                // -1 and no thread at all are every one.
                ulong one = 0;
                if (at < packet.Length && packet[at] == ':')
                {
                    at++;
                    if (at + 1 < packet.Length && packet[at] == '-' && packet[at + 1] == '1')
                    {
                        at += 2;
                    }
                    else if (!Hex.TryParse(packet, ref at, out one))
                    {
                        Reply(Error);
                        return;
                    }
                }

                for (var i = left.Count - 1; i >= 0; i--)
                {
                    var thread = left[i];
                    if (one != 0 && one != thread)
                        continue;
                    left.RemoveAt(i);
                    run.Add(thread);
                    if (steps && (plan.Step == 0 || thread == _thread))
                        plan.Step = thread;
                    if (signal != 0 && (plan.Deliver == 0 || thread == _thread))
                        plan.Deliver = thread;
                }
            }

            if (run.Count == 0)
            {
                Reply(Error);
                return;
            }

            // All of them, and so any that start meanwhile.
            plan.Threads = left.Count == 0 ? null : run.ToArray();
            Resume(plan);
        }

        // A stop that is not told yet comes before anything runs.
        private void Resume(ResumePlan plan)
        {
            if (!_attached)
            {
                Reply(Error);
                return;
            }

            _running = true;
            _target.Resume(plan);
            Look();
        }

        private void ReportStop(int signal, ulong thread, bool isBreakpoint)
        {
            _running = false;
            _signal = signal;
            _atBreakpoint = isBreakpoint;
            if (thread != 0)
                _thread = thread;
            else if (!Has(_thread))
                _thread = First();
            Reply(StopReply());
        }

        private void Forget()
        {
            _attached = false;
            _loadAddress = 0;
            _running = false;
            _thread = 0;
            _atBreakpoint = false;
        }

        // Hg<thread> and Hc<thread>: the thread the next registers are read from. All threads run or none do, so Hc changes nothing.
        private void SelectThread(string packet)
        {
            if (packet.Length >= 2 && packet[1] == 'g' && !Is(packet, "Hg-"))
            {
                var at = 2;
                if (!Hex.TryParse(packet, ref at, out var thread) || (thread != 0 && !Has(thread)))
                {
                    Reply(Error);
                    return;
                }

                if (thread != 0)
                    _thread = thread;
            }

            Reply(Ok);
        }

        private bool Has(ulong thread)
        {
            var threads = _attached ? _target.Threads() : new ulong[0];
            for (var i = 0; i < threads.Length; i++)
            {
                if (threads[i] == thread)
                    return true;
            }

            return false;
        }

        private ulong First()
        {
            var threads = _target.Threads();
            return threads.Length == 0 ? 0 : threads[0];
        }

        private string ThreadList()
        {
            var threads = _attached ? _target.Threads() : new ulong[0];
            var text = threads.Length == 0 ? "l" : "m";
            for (var i = 0; i < threads.Length && text.Length < PacketReader.MaxPacket - 20; i++)
                text += (i == 0 ? "" : ",") + Hex.Number(threads[i]);
            return text;
        }

        private string AllRegisters()
        {
            var words = _attached ? _target.Registers(_thread) : null;
            if (words == null)
                return Error;
            var chars = 0;
            for (var i = 0; i < _layout.Count; i++)
                chars += _layout[i].Bits / 4;
            var text = new char[chars];
            var at = 0;
            for (var i = 0; i < _layout.Count; i++)
                AppendRegister(text, ref at, _layout[i], words);
            return new string(text);
        }

        private string OneRegister(string packet)
        {
            var at = 1;
            if (!Hex.TryParse(packet, ref at, out var number) || number >= (ulong)_layout.Count)
                return Error;
            var words = _attached ? _target.Registers(_thread) : null;
            if (words == null)
                return Error;
            var register = _layout[(int)number];
            var text = new char[register.Bits / 4];
            at = 0;
            AppendRegister(text, ref at, register, words);
            return new string(text);
        }

        // Little-endian, as every architecture here; 'x' digits for one the kernel does not give.
        private static void AppendRegister(char[] text, ref int at, RegisterLayout.Register register, ulong[] words)
        {
            for (var i = 0; i < register.Bits / 8; i++)
            {
                if (register.Word < 0)
                    text[at] = text[at + 1] = 'x';
                if (register.Word < 0)
                    at += 2;
                else
                    Hex.AppendByte(text, ref at, (byte)(words[register.Word] >> (8 * i)));
            }
        }

        // m<address>,<length>: what can be read of it, a page at a time, or an error when the first byte cannot.
        private string Memory(string packet)
        {
            var at = 1;
            if (!_attached || !Hex.TryParse(packet, ref at, out var address) || at >= packet.Length || packet[at++] != ','
                || !Hex.TryParse(packet, ref at, out var asked) || at != packet.Length)
                return Error;
            var length = asked > MaxMemoryBytes ? MaxMemoryBytes : (int)asked;
            var bytes = new byte[length];
            var done = 0;
            while (done < length)
            {
                var inPage = PageBytes - ((address + (ulong)done) & (PageBytes - 1));
                var piece = (ulong)(length - done) < inPage ? length - done : (int)inPage;
                if (!_target.Read(address + (ulong)done, bytes.AsSpan(done, piece)))
                    break;
                done += piece;
            }

            if (done == 0 && length != 0)
                return Error;
            var text = new char[done * 2];
            at = 0;
            for (var i = 0; i < done; i++)
                Hex.AppendByte(text, ref at, bytes[i]);
            return new string(text);
        }

        // G<every register>: what the kernel does not give is not looked at.
        private bool WriteAllRegisters(string packet)
        {
            var words = _attached ? _target.Registers(_thread) : null;
            if (words == null)
                return false;
            var at = 1;
            for (var i = 0; i < _layout.Count; i++)
            {
                var digits = _layout[i].Bits / 4;
                if (_layout[i].Word >= 0 && !TryReadRegister(packet, at, digits, out words[_layout[i].Word]))
                    return false;
                at += digits;
            }

            return at == packet.Length && _target.SetRegisters(_thread, words);
        }

        // P<number>=<value>
        private bool WriteOneRegister(string packet)
        {
            var at = 1;
            if (!Hex.TryParse(packet, ref at, out var number) || number >= (ulong)_layout.Count || at >= packet.Length || packet[at++] != '=')
                return false;
            var register = _layout[(int)number];
            var words = _attached && register.Word >= 0 ? _target.Registers(_thread) : null;
            return words != null && at + register.Bits / 4 == packet.Length && TryReadRegister(packet, at, register.Bits / 4, out words[register.Word])
                && _target.SetRegisters(_thread, words);
        }

        // Little-endian, at most 64 bits.
        private static bool TryReadRegister(string text, int at, int digits, out ulong value)
        {
            value = 0;
            if (at + digits > text.Length)
                return false;
            for (var i = 0; i < digits; i += 2)
            {
                if (!TryReadByte(text, at + i, out var part))
                    return false;
                value |= (ulong)part << (4 * i);
            }

            return true;
        }

        private static bool TryReadByte(string text, int at, out byte value)
        {
            var high = Hex.Digit(text[at]);
            var low = Hex.Digit(text[at + 1]);
            value = (byte)(high << 4 | low);
            return high >= 0 && low >= 0;
        }

        // M<address>,<length>:<bytes>
        private bool WriteMemory(string packet)
        {
            var at = 1;
            if (!_attached || !Hex.TryParse(packet, ref at, out var address) || at >= packet.Length || packet[at++] != ','
                || !Hex.TryParse(packet, ref at, out var length) || at >= packet.Length || packet[at++] != ':'
                || length > PacketReader.MaxPacket || packet.Length - at != (int)length * 2)
                return false;
            var bytes = new byte[(int)length];
            for (var i = 0; i < bytes.Length; i++)
            {
                if (!TryReadByte(packet, at + 2 * i, out bytes[i]))
                    return false;
            }

            return bytes.Length == 0 || _target.Write(address, bytes);
        }

        // Z0,<address>,<kind> and z0: the kind is the length of GDB's own breakpoint, which need not be this one's. Other types are watchpoints
        // and the CPU's own breakpoints.
        private string Breakpoint(string packet)
        {
            if (!Is(packet.Substring(1), "0,"))
                return Unsupported;
            var at = 3;
            if (!_attached || !Hex.TryParse(packet, ref at, out var address) || at >= packet.Length || packet[at++] != ','
                || !Hex.TryParse(packet, ref at, out _) || at != packet.Length)
                return Error;
            if (packet[0] == 'Z')
                return _target.SetBreakpoint(address) ? Ok : Error;
            _target.ClearBreakpoint(address);
            return Ok;
        }

        // <offset>,<length> of the description: 'm' and a piece with more to come, or 'l' and the last.
        private string Description(string packet, int at)
        {
            if (!Hex.TryParse(packet, ref at, out var offset) || at >= packet.Length || packet[at++] != ','
                || !Hex.TryParse(packet, ref at, out var length))
                return Error;
            var text = _layout.Description;
            if (offset >= (ulong)text.Length)
                return "l";
            var left = (ulong)text.Length - offset;
            const ulong most = PacketReader.MaxPacket / 2;
            var take = length < most ? length : most;
            return take >= left ? "l" + text.Substring((int)offset) : "m" + text.Substring((int)offset, (int)take);
        }

        private string StopReply() => "T" + TwoDigits(_signal) + (_atBreakpoint && _tellsBreakpoints ? "swbreak:;" : "")
            + (_thread == 0 ? "" : "thread:" + Hex.Number(_thread) + ";");

        // Two digits from `at` on that are not 00.
        private static bool IsSignal(string packet, int at) => Hex.TryParse(packet, ref at, out var signal) && signal != 0;

        private static string TwoDigits(int value)
        {
            var text = new char[2];
            var at = 0;
            Hex.AppendByte(text, ref at, (byte)value);
            return new string(text);
        }

        // On GDB's console, before the command's own reply.
        private void Print(string text) => Reply("O" + Hex.Text(text));

        // Every reply is ASCII without '$', '#', '}' or '*', so none needs escaping; the XML description has none either.
        private void Reply(string data)
        {
            var bytes = new byte[data.Length + 4];
            byte sum = 0;
            bytes[0] = (byte)'$';
            for (var i = 0; i < data.Length; i++)
            {
                bytes[i + 1] = (byte)data[i];
                sum += (byte)data[i];
            }

            var tail = new char[2];
            var at = 0;
            Hex.AppendByte(tail, ref at, sum);
            bytes[data.Length + 1] = (byte)'#';
            bytes[data.Length + 2] = (byte)tail[0];
            bytes[data.Length + 3] = (byte)tail[1];
            _last = bytes;
            _send(bytes);
        }

        private static bool Is(string text, string start)
        {
            if (text.Length < start.Length)
                return false;
            for (var i = 0; i < start.Length; i++)
            {
                if (text[i] != start[i])
                    return false;
            }

            return true;
        }
    }
}
