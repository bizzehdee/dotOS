#nullable enable
using System;
using System.Text;

namespace DotKernel.Fetch
{
    /// <summary>
    /// Reads the answer to a GET of HTTP/1.1 (RFC 9112, #93) as it comes, in pieces of any length: its head, then what is in it, however the server says where that ends.
    /// What contradicts itself is refused. Pure: tested on the host.
    /// </summary>
    internal sealed class HttpReply
    {
        private const int MaxHeadCharacters = 64 * 1024;
        private const int MaxLineCharacters = 16 * 1024;
        private const int MaxInterim = 16;                  // answers before the answer, such as 103

        private readonly StringBuilder _line = new StringBuilder();
        private Part _part = Part.Status;
        private int _headCharacters;
        private int _interim;
        private bool _hasCarriageReturn;
        private bool _hasLength;
        private bool _isChunked;
        private ulong _left;                                // of the body, or of the piece of it

        private enum Part
        {
            Status,
            Headers,
            Body,
            BodyToTheEnd,
            PieceLength,
            Piece,
            PieceEnd,
            Trailers,
            Done,
            Failed,
        }

        /// <summary>The number of the answer, such as 200; 0 until it is known.</summary>
        public int Code { get; private set; }

        /// <summary>Where else to look; empty when the server did not say.</summary>
        public string Location { get; private set; } = string.Empty;

        /// <summary>Whether the head is there: from then on <see cref="Code"/> and <see cref="Location"/> stay.</summary>
        public bool HasHead => _part is not (Part.Status or Part.Headers or Part.Failed);

        public bool IsWhole => _part == Part.Done;

        public bool IsWrong => _part == Part.Failed;

        /// <summary>Takes the next bytes.</summary>
        /// <param name="take">Gets what is in it; false from it ends this.</param>
        /// <returns>False when nothing more is wanted: it is whole, wrong, or was not taken.</returns>
        public bool Add(ReadOnlySpan<byte> bytes, HttpBodyTaker take)
        {
            var at = 0;
            while (at < bytes.Length && _part is not (Part.Done or Part.Failed))
            {
                if (_part is Part.Body or Part.BodyToTheEnd or Part.Piece)
                {
                    var count = bytes.Length - at;
                    if (_part != Part.BodyToTheEnd && (ulong)count > _left)
                        count = (int)_left;
                    if (!take(bytes.Slice(at, count)))
                        return false;
                    at += count;
                    if (_part == Part.BodyToTheEnd)
                        continue;
                    _left -= (ulong)count;
                    if (_left == 0)
                        _part = _part == Part.Body ? Part.Done : Part.PieceEnd;
                    continue;
                }

                TakeCharacter(bytes[at++]);
            }

            return _part is not (Part.Done or Part.Failed);
        }

        /// <summary>The connection has ended, in good order. Whether that was all is then <see cref="IsWhole"/>.</summary>
        public void End()
        {
            if (_part != Part.Done)
                _part = _part == Part.BodyToTheEnd ? Part.Done : Part.Failed;
        }

        private void TakeCharacter(byte value)
        {
            if (_hasCarriageReturn != (value == '\n') || _line.Length > MaxLineCharacters)
            {
                _part = Part.Failed;                        // a line ends with both, and neither is anywhere else
                return;
            }

            _hasCarriageReturn = value == '\r';
            if (value == '\r')
                return;
            if (value != '\n')
            {
                if (_part is not (Part.PieceLength or Part.PieceEnd) && ++_headCharacters > MaxHeadCharacters)
                    _part = Part.Failed;
                else
                    _line.Append((char)value);
                return;
            }

            var line = _line.ToString();
            _line.Clear();
            var isRight = _part switch
            {
                Part.Status => TakeStatus(line),
                Part.Headers => line.Length == 0 ? EndHeaders() : TakeHeader(line),
                Part.PieceLength => TakePieceLength(line),
                Part.PieceEnd => line.Length == 0 && Become(Part.PieceLength),
                _ => line.Length != 0 || Become(Part.Done),         // what comes after the last piece says nothing here
            };
            if (!isRight)
                _part = Part.Failed;
        }

        private bool Become(Part part)
        {
            _part = part;
            return true;
        }

        // HTTP/1.1 200 OK
        private bool TakeStatus(string line)
        {
            if (line.Length < 12 || !line.StartsWith("HTTP/1.") || line[7] is not ('0' or '1') || line[8] != ' ' || (line.Length > 12 && line[12] != ' '))
                return false;
            if (!uint.TryParse(line.Substring(9, 3), out var code) || code is < 100 or > 599)
                return false;
            Code = (int)code;
            return Become(Part.Headers);
        }

        private bool TakeHeader(string line)
        {
            var colon = line.IndexOf(':');
            if (colon <= 0 || line[0] is ' ' or '\t' || line[colon - 1] is ' ' or '\t')
                return false;
            var value = line.Substring(colon + 1).Trim();
            switch (Small(line.Substring(0, colon)))
            {
                case "content-length":
                    // Twice, or besides pieces: two readers could see two different answers.
                    if (_hasLength || !ulong.TryParse(value, out _left))
                        return false;
                    _hasLength = true;
                    return true;
                case "transfer-encoding":
                    if (_isChunked || Small(value) != "chunked")
                        return false;
                    _isChunked = true;
                    return true;
                case "location":
                    Location = value;
                    return true;
                default:
                    return true;
            }
        }

        private bool EndHeaders()
        {
            if (_isChunked && _hasLength)
                return false;
            if (Code < 200)
            {
                // Another comes after it.
                Location = string.Empty;
                var isPlain = !_isChunked && !_hasLength && Code != 101 && ++_interim <= MaxInterim;
                Code = 0;
                return isPlain && Become(Part.Status);
            }

            return Become(Code is 204 or 304 || (_hasLength && _left == 0) ? Part.Done : _isChunked ? Part.PieceLength : _hasLength ? Part.Body : Part.BodyToTheEnd);
        }

        // In hexadecimal, and something after a semicolon that means nothing here.
        private bool TakePieceLength(string line)
        {
            _left = 0;
            var digits = 0;
            for (; digits < line.Length && line[digits] is not (';' or ' ' or '\t'); digits++)
            {
                var c = line[digits];
                var digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
                if (digit < 0 || digits == 15)
                    return false;
                _left = (_left << 4) | (uint)digit;
            }

            return digits != 0 && Become(_left == 0 ? Part.Trailers : Part.Piece);
        }

        private static string Small(string text)
        {
            var letters = new char[text.Length];
            for (var i = 0; i < letters.Length; i++)
                letters[i] = text[i] is >= 'A' and <= 'Z' ? (char)(text[i] + 32) : text[i];
            return new string(letters);
        }
    }

    internal delegate bool HttpBodyTaker(ReadOnlySpan<byte> part);
}
