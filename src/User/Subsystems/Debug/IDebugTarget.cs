#nullable enable
using System;
using DotOS.Abi;
using DotOS.Interfaces;

namespace DotOS.DebugSubsystem
{
    /// <summary>Which threads go on, and how (#195).</summary>
    internal sealed class ResumePlan
    {
        /// <summary>The threads that go on; null for all. The others stay stopped.</summary>
        public ulong[]? Threads { get; set; }

        /// <summary>The one among them that runs a single instruction; 0 for none.</summary>
        public ulong Step { get; set; }

        /// <summary>The thread whose fault happens after all, as with no debugger, which ends the app; 0 for none.</summary>
        public ulong Deliver { get; set; }
    }

    /// <summary>
    /// What <see cref="GdbServer"/> debugs (#61): one app at a time. All of its threads stop together, and those that a
    /// <see cref="ResumePlan"/> names go on together. The Debug subsystem's is <c>AppTarget</c>; tests give their own.
    /// </summary>
    internal interface IDebugTarget
    {
        /// <summary>Asks the owner for developer mode: Ok once granted, WouldBlock while the prompt is up, MissingRights when refused.</summary>
        Status Enable();

        /// <summary>The <paramref name="index"/>th running app; <see cref="Status.NotFound"/> past the last, MissingRights before developer mode.</summary>
        Status App(uint index, out ulong id, out string name);

        /// <summary>
        /// Starts the app <paramref name="name"/>, which then waits before its first instruction until <see cref="Attach"/>.
        /// <see cref="Status.MissingRights"/> before developer mode.
        /// </summary>
        Status Start(string name, string arguments, out ulong id);

        /// <summary>An event of the system's log (#207), as <see cref="ILog.Read"/> gives it. <see cref="Status.MissingRights"/> before developer mode.</summary>
        Status LogEvent(ulong index, out ulong number, out string component, out LogLevel level, out ulong time, out string message);

        /// <summary>Attaches to app <paramref name="id"/> and stops it. <paramref name="loadAddress"/> is what was added to the addresses in its program file.</summary>
        Status Attach(ulong id, out ulong loadAddress);

        /// <summary>Takes every breakpoint out and lets the app go on, no longer debugged. A fault it is held in then happens as if never seen.</summary>
        void Detach();

        /// <summary>Ends the app, which is then no longer attached; false when that failed.</summary>
        bool Kill();

        /// <summary>Stops every thread.</summary>
        void Stop();

        /// <summary>
        /// Lets the threads of <paramref name="plan"/> run, each from the instruction it is at. Nothing runs when one of them has a stop that
        /// <see cref="TakeStop"/> has not told yet.
        /// </summary>
        void Resume(ResumePlan plan);

        /// <summary>
        /// Once, and with the app stopped: a fault, a breakpoint or the end of a step in a thread that was to run. False when there is none, and
        /// the app, if it ran, runs on. <paramref name="isBreakpoint"/>: at one that <see cref="SetBreakpoint"/> has set.
        /// </summary>
        bool TakeStop(out ulong thread, out int signal, out bool isBreakpoint);

        /// <summary>The numbers of its threads, lowest first.</summary>
        ulong[] Threads();

        /// <summary>A stopped thread's registers, as the <c>ThreadRegisters</c> words; null when it has gone.</summary>
        ulong[]? Registers(ulong thread);

        /// <summary>Gives a stopped thread other registers; false when it cannot have them, as in the middle of a system call.</summary>
        bool SetRegisters(ulong thread, ulong[] words);

        /// <summary>
        /// Reads the app's memory, without the breakpoints in it; false, with nothing promised about <paramref name="destination"/>, when not
        /// all of it is mapped.
        /// </summary>
        bool Read(ulong address, Span<byte> destination);

        /// <summary>Changes the app's memory, and leaves the breakpoints in it; false when not all of it is mapped.</summary>
        bool Write(ulong address, ReadOnlySpan<byte> bytes);

        /// <summary>Puts a breakpoint where an instruction begins. One that is there already is left as it is.</summary>
        bool SetBreakpoint(ulong address);

        /// <summary>Takes one out, if it is there.</summary>
        void ClearBreakpoint(ulong address);
    }
}
