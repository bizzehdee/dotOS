#nullable enable
using System;
using DotKernel.Abi;

namespace DotKernel.DeploySubsystem
{
    /// <summary>What a received package goes to: <c>IPackages</c>' deploying half.</summary>
    internal interface IDeployTarget
    {
        /// <summary><see cref="Status.WouldBlock"/> while the owner is being asked.</summary>
        Status Begin(ulong length);

        Status Part(ReadOnlySpan<byte> data);

        Status End(out string name, out string version, out string problem);
    }

    /// <summary>
    /// The machine's side of <c>dk deploy</c> (#78, docs/toolchain.md, "Deploying to a running machine") on a line whose other end is not known.
    /// It takes <c>DKDEPLOY 1 &lt;length&gt;</c> and a new line, answers with a line that begins with <c>wait</c>, <c>send</c> or <c>no</c>,
    /// takes that many bytes after <c>send</c>, and ends with <c>done</c> or <c>no</c>. <c>late</c> says that a package stopped coming and that
    /// the line is free again. For one thread. Pure: tested on the host.
    /// </summary>
    internal sealed class DeployReceiver
    {
        public const ulong SilenceNanoseconds = 5_000_000_000;
        private const string Request = "DKDEPLOY 1 ";
        private const int MaxLine = 40;
        private const int MaxDigits = 10;

        private readonly IDeployTarget _target;
        private readonly Action<string> _answer;
        private readonly char[] _line = new char[MaxLine];
        private int _lineLength;
        private ulong _asking;              // the length of the package that the owner is being asked about
        private ulong _left;                // of the one that is coming
        private ulong _lastByte;

        /// <param name="answer">Sends a line, without its end.</param>
        public DeployReceiver(IDeployTarget target, Action<string> answer)
        {
            _target = target;
            _answer = answer;
        }

        public void Feed(ReadOnlySpan<byte> data, ulong now)
        {
            _lastByte = now;
            while (data.Length != 0)
            {
                if (_left != 0)
                {
                    var count = (ulong)data.Length < _left ? data.Length : (int)_left;
                    Take(data.Slice(0, count));
                    data = data.Slice(count);
                    continue;
                }

                AddToLine(data[0]);
                data = data.Slice(1);
            }
        }

        /// <summary>To be called now and then: the owner may have answered, or the other end gone.</summary>
        public void Look(ulong now)
        {
            if (_asking != 0)
            {
                Begin(_asking, isAgain: true);
                _lastByte = now;            // it was the owner who took this long
            }

            if (_left == 0 || now - _lastByte < SilenceNanoseconds)
                return;
            _left = 0;
            _answer("late");
        }

        private void Take(ReadOnlySpan<byte> part)
        {
            var status = _target.Part(part);
            _left -= (ulong)part.Length;
            if (status != Status.Ok)
            {
                // The rest is still on its way, and is not to be taken for a request: what is no request is passed over.
                _left = 0;
                _answer("no the machine could not store it: status " + ((ulong)status).ToString());
                return;
            }

            if (_left != 0)
                return;
            status = _target.End(out var name, out var version, out var problem);
            _answer(status == Status.Ok ? "done " + name + " " + version : "no " + (problem.Length != 0 ? problem : "status " + ((ulong)status).ToString()));
        }

        private void AddToLine(byte value)
        {
            if (value != '\n')
            {
                // One that is too long is none.
                if (_lineLength <= MaxLine)
                    _lineLength++;
                if (_lineLength <= MaxLine)
                    _line[_lineLength - 1] = (char)value;
                return;
            }

            var length = _lineLength;
            _lineLength = 0;
            if (length > MaxLine)
                return;
            var line = new string(_line, 0, length);
            if (line.StartsWith(Request) && TryLength(line.Substring(Request.Length), out var bytes))
                Begin(bytes, isAgain: false);
        }

        private void Begin(ulong length, bool isAgain)
        {
            var status = _target.Begin(length);
            _asking = status == Status.WouldBlock ? length : 0;
            if (status == Status.WouldBlock)
            {
                if (!isAgain)
                    _answer("wait for the owner's answer at the machine");
                return;
            }

            if (status == Status.Ok)
                _left = length;
            _answer(status == Status.Ok ? "send"
                : status == Status.MissingRights ? "no the owner did not allow it"
                : "no status " + ((ulong)status).ToString());
        }

        private static bool TryLength(string text, out ulong length)
        {
            length = 0;
            if (text.Length == 0 || text.Length > MaxDigits)
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
                length = length * 10 + (ulong)(text[i] - '0');
            }

            return length != 0;
        }
    }
}
