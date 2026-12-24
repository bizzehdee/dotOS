#nullable enable
namespace DotKernel.AcpiSubsystem.Aml
{
    /// <summary>What the interpreter needs from outside (#62): the ACPI subsystem gives the real thing, the host tests a simulated one.</summary>
    internal interface IAmlHost
    {
        /// <summary>Monotonic time, for timeouts and <c>Timer</c>.</summary>
        ulong Nanoseconds { get; }

        /// <summary>One evaluation runs at a time: it holds this, and lets go of it while it waits.</summary>
        void Enter();

        void Leave();

        void Sleep(uint milliseconds);

        void Stall(uint microseconds);

        /// <summary>
        /// Reads or writes <paramref name="bytes"/> (1, 2, 4 or 8) at <paramref name="address"/> in the region's space, already
        /// checked against its length. In PCI configuration space the address has the function too (<see cref="AmlPci"/>).
        /// </summary>
        AmlError AccessRegion(AmlRegion region, ulong address, int bytes, bool write, ref ulong value);

        /// <summary>The firmware table with these names (an empty one matches any), for <c>LoadTable</c> and <c>DataTableRegion</c>; null when there is none.</summary>
        byte[]? FindTable(string signature, string oemId, string oemTableId);

        void Notify(AmlNode node, ulong value);

        /// <summary>
        /// Takes the lock that <c>\_GL</c> shares with the firmware (#66); false while the firmware has it. Each success is followed by
        /// one <see cref="GiveLock"/>.
        /// </summary>
        bool TryTakeLock();

        void GiveLock();

        void Fatal(byte type, uint code, ulong argument);

        /// <summary>What the code stores to <c>Debug</c>.</summary>
        void DebugOutput(string text);

        /// <summary>A part of a table that was skipped because it failed, and where.</summary>
        void LoadProblem(AmlError error, string where);
    }
}
