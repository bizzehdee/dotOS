using System;
using System.Runtime;
using System.Runtime.CompilerServices;
using DotKernel.Core.Rt;
using DotOS.Abi;

namespace DotOS.User.Runtime.Exceptions
{
    /// <summary>
    /// What an exception on its way is doing (#120), on the stack of its <see cref="ExceptionDispatch"/>, and linked from the thread's record, the newest first. Each one but the newest
    /// is running a handler, in which the next was thrown.
    /// </summary>
    internal unsafe struct ActiveException
    {
        public ActiveException* Outer;

        /// <summary>The object. The collector finds it here, as it looks at every word of the stack.</summary>
        public nint Exception;

        /// <summary>The frame of the method that the running handler belongs to,</summary>
        public FrameRegisters* Frame;

        /// <summary>and the number of the handler's clause.</summary>
        public int Clause;

        public bool IsFilter;
    }

    /// <summary>
    /// <c>throw</c> in a user program (#120), in two passes as in .NET: the first goes up the stack to a <c>catch</c> that takes the exception, asking filters on the way, and the second runs
    /// every <c>finally</c> up to there and then the <c>catch</c>. Handlers are functions of their own (funclets), which <c>Exceptions.S</c> calls with their method's registers. An
    /// exception that leaves a handler goes on from the method that the handler belongs to, outside the clause it is of.
    /// </summary>
    internal static unsafe class ExceptionDispatch
    {
        private const uint ProgramExceptionFrames = 0x6474_E550;        // PT_GNU_EH_FRAME
        private const int None = -1;

        private static CallFrames s_frames;

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_call_handler")]
        private static extern ulong CallHandler(ulong handler, FrameRegisters* frame, nint exception);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_handler_return")]
        private static extern ulong HandlerReturn();

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_resume")]
        private static extern void Resume(FrameRegisters* frame);

        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("dk_authenticate")]
        private static extern ulong Authenticate(ulong returnAddress, ulong stackPointer);

        /// <summary>Finds the image's call frame data.</summary>
        public static void Initialise()
        {
            if (!ImageTls.TryFindProgram(Start.Info->ImageBase, ProgramExceptionFrames, out var index, out var bytes) || !s_frames.Initialise((byte*)index, bytes, ImageTls.Machine))
                RuntimeFailure.Now("the image's call frames are not laid out as the runtime reads them");
            OutOfMemory = new OutOfMemoryException();
        }

        /// <summary>Made in advance: when it is thrown there is no memory for one.</summary>
        public static Exception OutOfMemory { get; private set; }

        private static ulong Check(ulong returnAddress, ulong stackPointer) => Authenticate(returnAddress, stackPointer);

        // From dk_throw: the registers of the method that threw, as they are after the call. An exception of 0 is the one that is being handled, thrown again.
        [RuntimeExport("dk_dispatch")]
        private static void Dispatch(nint exception, FrameRegisters* thrower, bool isAgain)
        {
            var record = Thread.CurrentRecord;
            if (record == null)
                RuntimeFailure.Now("an exception on a thread that Thread.Start did not start");
            if (isAgain)
                exception = record->Active == null ? 0 : record->Active->Exception;
            if (exception == 0)
            {
                object missing = new NullReferenceException();
                exception = Unsafe.As<object, nint>(ref missing);
            }

            ActiveException active = default;
            active.Exception = exception;
            active.Outer = record->Active;
            record->Active = &active;

            var frame = *thrower;
            var walk = new Walk { Record = record, Outer = active.Outer, StackLow = (ulong)&active, After = None };
            ulong handler;
            int clause;
            while (!TryFindCatch(ref walk, ref active, &frame, out handler, out clause))
            {
                if (walk.IsInFilter)
                    break;
                if (walk.IsOutermost || !walk.TryGoUp(ref frame))
                    Unhandled(exception);
            }

            var last = walk.Frames;
            var endsFilter = walk.IsInFilter;
            frame = *thrower;
            walk = new Walk { Record = record, Outer = active.Outer, StackLow = (ulong)&active, After = None };
            while (true)
            {
                RunFinallies(ref walk, ref active, &frame, walk.Frames == last && !endsFilter ? clause : int.MaxValue);
                if (walk.Frames == last)
                    break;
                if (!walk.TryGoUp(ref frame))
                    RuntimeFailure.Now("an exception's second way up the stack is another than its first");
            }

            if (endsFilter)
            {
                // The filter that it was thrown in gives false, as if it had returned that.
                record->Active = walk.Outer;
                Resume(&frame);
            }

            active.Frame = &frame;
            active.Clause = clause;
            frame.Pc = CallHandler(handler, &frame, exception);

            // Every exception whose handler was below the frame that goes on is over.
            while (record->Active != null && (ulong)record->Active < StackPointer(frame))
                record->Active = record->Active->Outer;
            // The frames that it left are gone, but not what they held. The next method to be called has them in its own frame, where the collector takes each
            // word it has not written yet for a reference.
            for (var word = (ulong*)thrower; word < (ulong*)StackPointer(frame); word++)
                *word = 0;
            Resume(&frame);
        }

        /// <summary>One way up the stack.</summary>
        private struct Walk
        {
            public ThreadRecord* Record;

            /// <summary>The exception whose handler is the next one to be met.</summary>
            public ActiveException* Outer;

            public ulong StackLow;

            /// <summary>How many frames it has left behind.</summary>
            public int Frames;

            /// <summary>In this frame only clauses after this one count: that one's handler is where the exception comes from.</summary>
            public int After;

            /// <summary>It stands where a filter would return to.</summary>
            public bool IsInFilter;

            public bool IsOutermost;
            public CallFrameMethod Method;

            /// <summary>To the caller of the frame, or from a handler to the method that it belongs to.</summary>
            public bool TryGoUp(ref FrameRegisters frame)
            {
                fixed (CallFrames* frames = &s_frames)
                {
                    if (!frames->TryUnwind(Method, ref frame, StackLow, Record->StackHigh, &Check))
                        return false;
                }

                StackLow = StackPointer(frame);
                Frames++;
                After = None;
                if (frame.Pc != HandlerReturn())
                    return true;
                if (Outer == null)
                    return false;
                if (Outer->IsFilter)
                {
                    IsInFilter = true;
                    return true;
                }

                After = Outer->Clause;
                frame = *Outer->Frame;
                StackLow = StackPointer(frame);
                Outer = Outer->Outer;
                return true;
            }

            /// <summary>Begins with the clauses of the method that the frame is in.</summary>
            public MethodClauses Clauses(FrameRegisters* frame)
            {
                fixed (CallFrames* frames = &s_frames)
                {
                    if (!frames->TryFind(frame->Pc - 1, out Method))
                    {
                        IsOutermost = true;
                        return default;
                    }
                }

                var clauses = MethodClauses.Of(Method);
                IsOutermost = clauses.IsOutermost;
                return clauses;
            }
        }

        // First pass, one frame: a catch that takes the exception.
        private static bool TryFindCatch(ref Walk walk, ref ActiveException active, FrameRegisters* frame, out ulong handler, out int number)
        {
            handler = 0;
            number = None;
            if (walk.IsInFilter)
                return false;
            var clauses = walk.Clauses(frame);
            var address = frame->Pc - 1;
            var sameTry = new SameTry { After = walk.After };
            for (var i = 0; clauses.TryNext(out var clause); i++)
            {
                if (sameTry.IsPassedOver(i, clause) || address < clause.TryStart || address >= clause.TryEnd)
                    continue;
                if (clause.Kind == ClauseKind.Typed)
                {
                    if (Casting.AreAssignable(*(MethodTable**)active.Exception, (MethodTable*)clause.Type, boxedSource: true) != CastResult.Yes)
                        continue;
                }
                else if (clause.Kind == ClauseKind.Filter)
                {
                    active.Frame = frame;
                    active.Clause = i;
                    active.IsFilter = true;
                    var takes = (uint)CallHandler(clause.Filter, frame, active.Exception) != 0;
                    active.IsFilter = false;
                    if (!takes)
                        continue;
                }
                else
                {
                    continue;
                }

                handler = clause.Handler;
                number = i;
                return true;
            }

            return false;
        }

        // Second pass, one frame: each finally before the clause with the number `end`.
        private static void RunFinallies(ref Walk walk, ref ActiveException active, FrameRegisters* frame, int end)
        {
            if (walk.IsInFilter)
                return;
            var clauses = walk.Clauses(frame);
            var address = frame->Pc - 1;
            var sameTry = new SameTry { After = walk.After };
            for (var i = 0; i < end && clauses.TryNext(out var clause); i++)
            {
                if (sameTry.IsPassedOver(i, clause) || clause.Kind != ClauseKind.Fault || address < clause.TryStart || address >= clause.TryEnd)
                    continue;
                active.Frame = frame;
                active.Clause = i;
                CallHandler(clause.Handler, frame, active.Exception);
            }
        }

        // An exception out of a handler is not for the clauses up to the handler's own, nor for the others of the same try: in .NET another catch of it does not take what the first throws.
        private struct SameTry
        {
            public int After;
            private ulong _start;
            private ulong _end;

            public bool IsPassedOver(int number, in Clause clause)
            {
                if (After == None)
                    return false;
                if (number <= After)
                {
                    _start = clause.TryStart;
                    _end = clause.TryEnd;
                    return true;
                }

                if (clause.TryStart == _start && clause.TryEnd == _end)
                    return true;
                After = None;
                return false;
            }
        }

        private static ulong StackPointer(in FrameRegisters frame) =>
            frame.Values[ImageTls.Machine == ImageTls.MachineX64 ? 7 : ImageTls.Machine == ImageTls.MachineArm64 ? 31 : 2];

        private static void Unhandled(nint exception)
        {
            string message = null;
            try
            {
                if (Unsafe.As<nint, object>(ref exception) is Exception thrown)
                    message = thrown.Message;
            }
            catch
            {
                // The message is the program's own code, and that failed, too.
            }

            RuntimeFailure.Now(message ?? "unhandled exception");
        }
    }
}
