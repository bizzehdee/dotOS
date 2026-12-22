#nullable enable
using DotKernel.Abi;
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.AcpiSubsystem.EmbeddedControl;
using DotKernel.Hardware;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>
    /// What the interpreter gets from the system (#62): time, sleep, the firmware's tables and the log; and the hardware its
    /// regions name, one checked access at a time through the kernel (#63).
    /// </summary>
    internal sealed class AcpiHost : IAmlHost
    {
        // Firmware decides what is logged and how often; past these the log says no more.
        private const int MaxLines = 64;
        private const int MaxText = 120;

        private const ulong NanosecondsPerMicrosecond = 1000;

        private static Lock s_gate;

        private readonly FirmwareTables _tables;
        private readonly FirmwareRegions _regions;
        private readonly AmlAccessor _access;
        private int _lines;

        public AcpiHost(FirmwareTables tables, FirmwareRegions regions)
        {
            _tables = tables;
            _regions = regions;
            _access = Access;
        }

        public int Problems { get; private set; }

        /// <summary>What <c>EmbeddedControl</c> regions reach (#64); null while there is none.</summary>
        public EmbeddedController? Controller { get; set; }

        public ulong Nanoseconds => Clock.MonotonicNanoseconds;

        public void Enter() => s_gate.Enter();

        public void Leave() => s_gate.Exit();

        public void Sleep(uint milliseconds) => Thread.Sleep(milliseconds);

        public void Stall(uint microseconds)
        {
            var end = Nanoseconds + microseconds * NanosecondsPerMicrosecond;
            while (Nanoseconds < end)
            {
            }
        }

        public AmlError AccessRegion(AmlRegion region, ulong address, int bytes, bool write, ref ulong value)
        {
            if (region.Space == AmlSpace.EmbeddedController)
                return Controller == null ? AmlError.NoHandler : Controller.Access(address, bytes, write, ref value);
            var error = AmlRegionAccess.Access(_access, region.Space, address, bytes, write, ref value, out var refused);
            if (refused)
                Print("refused " + region.Node + (write ? " a write of " : " a read of ") + bytes.ToString() + " bytes at " + Hex(address));
            return error;
        }

        public byte[]? FindTable(string signature, string oemId, string oemTableId) => _tables.Find(signature, oemId, oemTableId);

        public void Notify(AmlNode node, ulong value) => Print("notify " + node + " " + value.ToString());

        public void Fatal(byte type, uint code, ulong argument) =>
            Print("the firmware reports a fatal error: type " + type.ToString() + ", code " + code.ToString() + ", argument " + argument.ToString());

        public void DebugOutput(string text) => Print("firmware: " + text);

        public void LoadProblem(AmlError error, string where)
        {
            Problems++;
            Print("skipped " + where + ": " + AmlErrors.Describe(error));
        }

        /// <summary>One access that does not come from a region: what is not allowed is refused, ports too.</summary>
        public AmlAccess Access(AmlSpace space, ulong address, int bytes, bool write, ref ulong value) =>
            _regions.Access((byte)space, address, bytes, write, ref value) switch
            {
                Status.Ok => AmlAccess.Done,
                Status.InvalidAddress => AmlAccess.NoAnswer,
                Status.NotFound or Status.NotImplemented => AmlAccess.Absent,
                _ => AmlAccess.Refused,
            };

        private static string Hex(ulong value)
        {
            var digits = 1;
            while (digits < 16 && value >> (4 * digits) != 0)
                digits++;
            var text = new char[digits];
            for (var i = 0; i < digits; i++)
                text[i] = "0123456789abcdef"[(int)(value >> (4 * (digits - 1 - i)) & 0xF)];
            return "0x" + new string(text);
        }

        public void Print(string text)
        {
            if (_lines > MaxLines)
                return;
            Debug.Print(_lines++ == MaxLines ? "more is not logged" : Printable(text));
        }

        // Firmware's strings may hold anything, and the log goes to a terminal.
        private static string Printable(string text)
        {
            var kept = new char[text.Length < MaxText ? text.Length : MaxText];
            for (var i = 0; i < kept.Length; i++)
                kept[i] = text[i] >= ' ' && text[i] <= '~' ? text[i] : '?';
            return new string(kept);
        }
    }
}
