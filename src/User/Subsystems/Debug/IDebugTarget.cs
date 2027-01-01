#nullable enable
using System;
using DotOS.Abi;

namespace DotOS.DebugSubsystem
{
    /// <summary>
    /// What <see cref="GdbServer"/> debugs (#61): one app at a time, all of its threads stopped or all running. The Debug
    /// subsystem's is <c>AppTarget</c>; tests give their own.
    /// </summary>
    internal interface IDebugTarget
    {
        /// <summary>Asks the owner for developer mode: Ok once granted, WouldBlock while the prompt is up, MissingRights when refused.</summary>
        Status Enable();

        /// <summary>The <paramref name="index"/>th running app; <see cref="Status.NotFound"/> past the last, MissingRights before developer mode.</summary>
        Status App(uint index, out ulong id, out string name);

        /// <summary>Attaches to app <paramref name="id"/> and stops it. <paramref name="loadAddress"/> is what was added to the addresses in its program file.</summary>
        Status Attach(ulong id, out ulong loadAddress);

        /// <summary>Lets the app go on, no longer debugged. A fault it is held in then happens as if never seen.</summary>
        void Detach();

        /// <summary>Stops every thread.</summary>
        void Stop();

        /// <summary>
        /// Lets every thread run. A fault the app is held in ends it with <paramref name="deliverFault"/>, as with no debugger;
        /// without, the instruction is tried again.
        /// </summary>
        void Continue(bool deliverFault);

        /// <summary>The numbers of its threads, lowest first.</summary>
        ulong[] Threads();

        /// <summary>A stopped thread's registers, as the <c>ThreadRegisters</c> words; null when it has gone.</summary>
        ulong[]? Registers(ulong thread);

        /// <summary>Reads the app's memory; false, with nothing promised about <paramref name="destination"/>, when not all of it is mapped.</summary>
        bool Read(ulong address, Span<byte> destination);
    }
}
