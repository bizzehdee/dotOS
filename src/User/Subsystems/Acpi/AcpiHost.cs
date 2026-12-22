#nullable enable
using DotKernel.AcpiSubsystem.Aml;
using DotKernel.User.Runtime;

namespace DotKernel.AcpiSubsystem
{
    /// <summary>
    /// What the interpreter gets from the system (#62): time, sleep, the firmware's tables and the log. It has no access to
    /// hardware, so an evaluation that reads a region fails (#63 adds the regions).
    /// </summary>
    internal sealed class AcpiHost : IAmlHost
    {
        // Firmware decides what is logged and how often; past these the log says no more.
        private const int MaxLines = 64;
        private const int MaxText = 120;

        private const ulong NanosecondsPerMicrosecond = 1000;

        private static Lock s_gate;

        private readonly FirmwareTables _tables;
        private int _lines;

        public AcpiHost(FirmwareTables tables) => _tables = tables;

        public int Problems { get; private set; }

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

        public AmlError AccessRegion(AmlRegion region, ulong offset, int bytes, bool write, ref ulong value) => AmlError.NoHandler;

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

        private void Print(string text)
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
