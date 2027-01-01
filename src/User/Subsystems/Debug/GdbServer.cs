#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.DebugSubsystem
{
    /// <summary>
    /// GDB's remote serial protocol (#61; the GDB manual's appendix "Remote Protocol"), enough for <c>target extended-remote</c>:
    /// list apps, attach, look at threads, registers and memory, stop, go on, detach. Writing registers or memory,
    /// breakpoints, stepping, starting and killing are not there: GDB gets an error, or the empty reply that means
    /// "unsupported". Pure: the caller feeds it bytes and sends what it writes.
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
        private const int MaxMemoryBytes = 512;
        private const ulong PageBytes = 4096;
        private const string Usage = "commands: enable (developer mode, which the owner of the machine is asked for), apps\n";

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
        private int _pendingSignal;
        private ulong _pendingThread;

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
                            ReportStop(SignalInterrupt, 0);
                        }

                        break;
                }
            }
        }

        /// <summary>
        /// Thread <paramref name="thread"/> of the app faulted, and is held there. Told at once while the app runs; else, a
        /// fault that raced the stop, when it next goes on.
        /// </summary>
        public void Faulted(ulong thread, int signal)
        {
            if (!_attached)
                return;
            if (!_running)
            {
                _pendingSignal = signal;
                _pendingThread = thread;
                return;
            }

            _target.Stop();
            ReportStop(signal, thread);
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
                if (_running)
                {
                    _target.Stop();
                    _running = false;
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
                    Reply(_attached ? StopReply(_signal, _thread) : "W00");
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
                case 'P':
                case 'M':
                case 'k':
                    Reply(Error);
                    break;
                case 'c':
                    Continue(false);
                    break;
                case 'C':
                    Continue(packet.Length >= 3 && !Is(packet, "C00"));
                    break;
                case 'D':
                    if (_attached)
                        _target.Detach();
                    Forget();
                    Reply(Ok);
                    break;
                case 'v':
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
                Reply("PacketSize=" + Hex.Number(PacketReader.MaxPacket) + ";QStartNoAckMode+;qXfer:features:read+");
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
            else
            {
                Print(Usage);
            }

            Reply(Ok);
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
                    Print("developer mode is off: use `monitor enable`\n");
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
            return StopReply(_signal, _thread);
        }

        private void Continue(bool deliverFault)
        {
            if (!_attached)
            {
                Reply(Error);
                return;
            }

            // A fault that arrived while it was being stopped is told now, before anything runs.
            if (_pendingSignal != 0)
            {
                var signal = _pendingSignal;
                _pendingSignal = 0;
                ReportStop(signal, _pendingThread);
                return;
            }

            _running = true;
            _target.Continue(deliverFault);
        }

        private void ReportStop(int signal, ulong thread)
        {
            _running = false;
            _signal = signal;
            if (thread != 0)
                _thread = thread;
            else if (!Has(_thread))
                _thread = First();
            Reply(StopReply(signal, _thread));
        }

        private void Forget()
        {
            _attached = false;
            _loadAddress = 0;
            _running = false;
            _thread = 0;
            _pendingSignal = 0;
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

        private static string StopReply(int signal, ulong thread) => "T" + TwoDigits(signal) + (thread == 0 ? "" : "thread:" + Hex.Number(thread) + ";");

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
