#nullable enable

using System;
using System.Collections.Generic;
using DotKernel.Abi;
using DotKernel.Crypto;
using DotKernel.User.Runtime;

namespace DotKernel.Tls
{
    public enum TlsState : byte
    {
        /// <summary>The two sides do not know each other yet. Nothing can be written or read.</summary>
        Connecting,
        Open,

        /// <summary>It is over, and <see cref="TlsClient.Problem"/> says why.</summary>
        Failed,
    }

    public enum TlsProblem : byte
    {
        None,

        /// <summary>The server is not who it should be: <see cref="TlsClient.CertificateProblem"/>.</summary>
        Certificate,

        /// <summary>The server has only versions before 1.3.</summary>
        OldVersion,

        /// <summary>The server ended it: <see cref="TlsClient.Alert"/>.</summary>
        Refused,

        /// <summary>The server does not keep to the protocol, or is none of TLS.</summary>
        Protocol,

        /// <summary>Something was changed on the way.</summary>
        Damaged,

        /// <summary>The connection ended without the server's word that this was all.</summary>
        CutShort,
    }

    /// <summary>
    /// The client's side of TLS 1.3 (RFC 8446, #93), which works on bytes: what comes from the server goes into <see cref="Receive"/>, and <see cref="Outgoing"/> goes to
    /// it. Certificates are always checked. There is no older version, no resumption, no early data and no certificate of the client's. One thread at a time.
    /// </summary>
    public sealed class TlsClient
    {
        private const int MaxMessageBytes = 128 * 1024;
        private const int MaxProtocolBytes = 255;
        private const int MaxProtocols = 16;
        private const int MaxUpdatesInARow = 32;            // each makes work, and none of it brings data
        private const ulong RecordsPerKey = 1UL << 23;      // §5.5: AES-GCM is good for 2^24.5

        // Alerts (§6).
        private const byte CloseNotify = 0;
        private const byte UnexpectedMessage = 10;
        private const byte BadRecord = 20;
        private const byte RecordOverflow = 22;
        private const byte BadCertificate = 42;
        private const byte CertificateExpired = 45;
        private const byte CertificateUnknown = 46;
        private const byte IllegalParameter = 47;
        private const byte UnknownAuthority = 48;
        private const byte DecodeError = 50;
        private const byte DecryptError = 51;
        private const byte ProtocolVersion = 70;
        private const byte UserCanceled = 90;
        private const byte MissingExtension = 109;
        private const byte UnsupportedExtension = 110;
        private const byte Warning = 1;
        private const byte Fatal = 2;

        // SHA-256 of "HelloRetryRequest": a ServerHello with this for its random number is one (§4.1.3).
        private static readonly byte[] s_retry =
        {
            0xCF, 0x21, 0xAD, 0x74, 0xE5, 0x9A, 0x61, 0x11, 0xBE, 0x1D, 0x8C, 0x02, 0x1E, 0x65, 0xB8, 0x91,
            0xC2, 0xA2, 0x11, 0x16, 0x7A, 0xBB, 0x8C, 0x5E, 0x07, 0x9E, 0x09, 0xE2, 0xC8, 0xA8, 0x33, 0x9C,
        };

        private readonly ClientHello? _hello;
        private readonly IServerProof _proof;
        private readonly string[] _protocols;
        private readonly bool _hasSentName;
        private readonly bool _looksOlder;
        private readonly byte[] _privateKey;
        private readonly byte[] _sessionId;
        private readonly ByteQueue _incoming = new ByteQueue();
        private readonly ByteQueue _outgoing = new ByteQueue();
        private readonly ByteQueue _handshake = new ByteQueue();
        private readonly ByteQueue _transcript = new ByteQueue();
        private readonly ByteQueue _data = new ByteQueue();
        private byte _expected = Handshake.ServerHello;     // 0 once it is open
        private bool _wasRetried;
        private bool _wantsCertificate;
        private bool _hasFinishedWriting;
        private int _updates;
        private ushort _suite;
        private KeySchedule? _schedule;
        private byte[] _serverSecret = Array.Empty<byte>();
        private byte[] _clientSecret = Array.Empty<byte>();
        private RecordKeys? _reading;
        private RecordKeys? _writing;

        private TlsClient(ClientHello? hello, byte[] firstMessage, byte[] sessionId, byte[] privateKey, IServerProof proof, bool hasSentName, string[] protocols)
        {
            _hello = hello;
            _sessionId = sessionId;
            _looksOlder = sessionId.Length != 0;
            _privateKey = privateKey;
            _proof = proof;
            _hasSentName = hasSentName;
            _protocols = protocols;
            SendPlain(TlsRecord.Handshake, 0x0301, firstMessage);
            _transcript.Append(firstMessage);
        }

        public TlsState State { get; private set; }

        public TlsProblem Problem { get; private set; }

        public CertificateProblem CertificateProblem { get; private set; }

        /// <summary>The number that the server gave with its refusal, or that it was given with ours (RFC 8446 §6).</summary>
        public byte Alert { get; private set; }

        /// <summary>Why it failed, all in one.</summary>
        public TlsFailure Failure => new TlsFailure(Problem, CertificateProblem, Alert);

        /// <summary>The one of the protocols that the server took; empty when it said nothing.</summary>
        public string Protocol { get; private set; } = string.Empty;

        /// <summary>Whether the server has said that nothing more comes.</summary>
        public bool HasEnded { get; private set; }

        /// <summary>What is to go to the server; <see cref="Sent"/> what did.</summary>
        public ReadOnlySpan<byte> Outgoing => _outgoing.Bytes;

        /// <summary>How much there is to read.</summary>
        public int Available => _data.Count;

        /// <param name="name">Who the server has to be.</param>
        /// <param name="roots">Whose word counts for that.</param>
        /// <param name="unixSeconds">What time it is, in seconds since 1970. With 0 no certificate is valid.</param>
        /// <param name="protocols">What is to be spoken inside, best first (RFC 7301), such as "http/1.1"; or nothing.</param>
        /// <returns>Null when a protocol's name cannot be sent, or the kernel gives no random numbers.</returns>
        public static TlsClient? Create(ServerName name, ITrustedRoots roots, long unixSeconds, params string[] protocols)
        {
            if (protocols.Length > MaxProtocols)
                return null;
            foreach (var each in protocols)
            {
                if (each.Length is 0 or > MaxProtocolBytes)
                    return null;
            }

            var random = new byte[ClientHello.RandomBytes];
            var sessionId = new byte[ClientHello.RandomBytes];
            var privateKey = new byte[X25519.KeyBytes];
            if (!TryFill(random) || !TryFill(sessionId) || !TryFill(privateKey))
                return null;
            return Create(new ClientHello(random, sessionId, X25519.PublicKey(privateKey)!, name.Name, protocols), privateKey, new ServerProof(name, roots, unixSeconds),
                name.Name.Length != 0, protocols);
        }

        internal static TlsClient Create(ClientHello hello, byte[] privateKey, IServerProof proof, bool hasSentName, string[] protocols) =>
            new TlsClient(hello, hello.Encode(default), hello.SessionId, privateKey, proof, hasSentName, protocols);

        /// <summary>For a recorded handshake.</summary>
        internal static TlsClient Replay(byte[] firstMessage, byte[] sessionId, byte[] privateKey, IServerProof proof) =>
            new TlsClient(null, firstMessage, sessionId, privateKey, proof, true, Array.Empty<string>());

        /// <summary>That many of <see cref="Outgoing"/> are on their way.</summary>
        public void Sent(int bytes) => _outgoing.Remove(bytes);

        /// <summary>What the server sent, in pieces of any length. To keep it from filling the memory, give nothing more while there is something to read.</summary>
        public void Receive(ReadOnlySpan<byte> bytes)
        {
            if (State == TlsState.Failed || HasEnded)
                return;
            _incoming.Append(bytes);
            while (State != TlsState.Failed && !HasEnded && TryTakeRecord())
            {
            }
        }

        /// <summary>The connection under it has ended. Unless the server said so before, somebody may have cut it off.</summary>
        public void ReceiveEnd()
        {
            if (!HasEnded)
                Fail(TlsProblem.CutShort, null);
        }

        /// <summary>What came, as much as there is and fits. Also after it failed: what is there was the server's.</summary>
        public int Read(Span<byte> into)
        {
            var count = Math.Min(into.Length, _data.Count);
            _data.Bytes.Slice(0, count).CopyTo(into);
            _data.Remove(count);
            return count;
        }

        /// <summary>Puts it, encrypted, into <see cref="Outgoing"/>. False unless it is open and <see cref="Finish"/> was not called.</summary>
        public bool Write(ReadOnlySpan<byte> data)
        {
            if (State != TlsState.Open || _hasFinishedWriting)
                return false;
            while (data.Length != 0)
            {
                var part = Math.Min(data.Length, RecordKeys.MaxContentBytes);
                Send(TlsRecord.ApplicationData, data.Slice(0, part));
                data = data.Slice(part);
            }

            return true;
        }

        /// <summary>Tells the server that nothing more comes. It can go on.</summary>
        public void Finish()
        {
            if (State != TlsState.Open || _hasFinishedWriting)
                return;
            Send(TlsRecord.Alert, new byte[] { Warning, CloseNotify });
            _hasFinishedWriting = true;
        }

        /// <summary>Forgets the keys, and what was not read.</summary>
        public void Close()
        {
            Forget();
            _data.Clear();
            if (State != TlsState.Failed)
                State = TlsState.Failed;
        }

        private static bool TryFill(byte[] bytes)
        {
            for (var i = 0; i < bytes.Length; i += 8)
            {
                if (CurrentProcess.RandomNumber(out var number) != Status.Ok)
                    return false;
                for (var j = 0; j < 8; j++)
                    bytes[i + j] = (byte)(number >> (8 * j));
            }

            return true;
        }

        // Records.

        private bool TryTakeRecord()
        {
            if (_incoming.Count < RecordKeys.HeaderBytes)
                return false;
            var header = _incoming.Bytes;
            var type = header[0];
            var length = (header[3] << 8) | header[4];
            if (type is < TlsRecord.ChangeCipherSpec or > TlsRecord.ApplicationData)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);
            if (length > (_reading == null ? RecordKeys.MaxContentBytes : RecordKeys.MaxSealedBytes))
                return Fail(TlsProblem.Protocol, RecordOverflow);
            if (_incoming.Count < RecordKeys.HeaderBytes + length)
                return false;
            var record = _incoming.Bytes.Slice(0, RecordKeys.HeaderBytes + length);
            var content = length;
            if (type == TlsRecord.ChangeCipherSpec)
            {
                // It means nothing, and is there for what is in between (§5). It is never encrypted.
                if (_expected == 0 || length != 1 || record[RecordKeys.HeaderBytes] != 1 || _handshake.Count != 0)
                    return Fail(TlsProblem.Protocol, UnexpectedMessage);
            }
            else
            {
                if (_reading != null)
                {
                    if (type != TlsRecord.ApplicationData)
                        return Fail(TlsProblem.Protocol, UnexpectedMessage);
                    if (!_reading.TryOpen(record, out type, out content))
                        return Fail(TlsProblem.Damaged, BadRecord);
                    if (content > RecordKeys.MaxContentBytes)
                        return Fail(TlsProblem.Protocol, RecordOverflow);
                }

                if (!TakeContent(type, record.Slice(RecordKeys.HeaderBytes, content)))
                    return false;
            }

            _incoming.Remove(RecordKeys.HeaderBytes + length);
            return true;
        }

        private bool TakeContent(byte type, ReadOnlySpan<byte> content)
        {
            // Between the parts of a message of the handshake there is nothing else.
            if (type != TlsRecord.Handshake && _handshake.Count != 0)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);
            switch (type)
            {
                case TlsRecord.Handshake when content.Length != 0:
                    _handshake.Append(content);
                    return TakeMessages();
                case TlsRecord.Alert when content.Length == 2:
                    return TakeAlert(content[1]);
                case TlsRecord.ApplicationData when _expected == 0:
                    _data.Append(content);
                    if (content.Length != 0)
                        _updates = 0;
                    return true;
                default:
                    return Fail(TlsProblem.Protocol, UnexpectedMessage);
            }
        }

        private bool TakeAlert(byte alert)
        {
            if (alert == UserCanceled)
                return true;                                // the end comes after it
            if (alert == CloseNotify && _expected == 0)
            {
                HasEnded = true;
                _incoming.Clear();
                return false;
            }

            Alert = alert;
            return Fail(alert == ProtocolVersion ? TlsProblem.OldVersion : TlsProblem.Refused, null);
        }

        private void Send(byte type, ReadOnlySpan<byte> content)
        {
            if (_expected == 0 && _writing!.Records >= RecordsPerKey)
                UpdateWriting();
            _writing!.Seal(type, content, _outgoing);
        }

        private void SendPlain(byte type, int version, ReadOnlySpan<byte> content)
        {
            _outgoing.AppendByte(type);
            _outgoing.AppendNumber(version, 2);
            _outgoing.AppendNumber(content.Length, 2);
            _outgoing.Append(content);
        }

        private void UpdateWriting()
        {
            _writing!.Seal(TlsRecord.Handshake, new byte[] { Handshake.KeyUpdate, 0, 0, 1, 0 }, _outgoing);
            _writing.Update();
        }

        /// <param name="alert">What the server is told; null when it is no use.</param>
        /// <returns>False.</returns>
        private bool Fail(TlsProblem problem, byte? alert)
        {
            if (State == TlsState.Failed)
                return false;
            Problem = problem;
            if (alert is { } number)
            {
                Alert = number;
                var content = new byte[] { Fatal, number };
                if (_hasFinishedWriting)
                {
                    // Nothing comes after that.
                }
                else if (_writing != null)
                {
                    _writing.Seal(TlsRecord.Alert, content, _outgoing);
                }
                else
                {
                    SendPlain(TlsRecord.Alert, Handshake.LegacyVersion, content);
                }
            }

            State = TlsState.Failed;
            Forget();
            return false;
        }

        private void Forget()
        {
            _reading?.Clear();
            _writing?.Clear();
            ForgetHandshake();
            _incoming.Clear();
            _handshake.Clear();
        }

        private void ForgetHandshake()
        {
            _schedule?.Clear();
            _transcript.Clear();
            Array.Clear(_privateKey, 0, _privateKey.Length);
            Array.Clear(_serverSecret, 0, _serverSecret.Length);
            Array.Clear(_clientSecret, 0, _clientSecret.Length);
        }

        // The handshake.

        private bool TakeMessages()
        {
            while (_handshake.Count >= Handshake.HeaderBytes)
            {
                var bytes = _handshake.Bytes;
                var length = (bytes[1] << 16) | (bytes[2] << 8) | bytes[3];
                if (length > MaxMessageBytes)
                    return Fail(TlsProblem.Protocol, DecodeError);
                if (bytes.Length < Handshake.HeaderBytes + length)
                    return true;
                var message = bytes.Slice(0, Handshake.HeaderBytes + length).ToArray();
                _handshake.Remove(message.Length);
                if (!TakeMessage(message))
                    return false;
            }

            return true;
        }

        private bool TakeMessage(byte[] message)
        {
            var type = message[0];
            var body = new WireReader(message, Handshake.HeaderBytes);
            if (_expected == 0)
            {
                return type == Handshake.KeyUpdate ? TakeKeyUpdate(body)
                    : type == Handshake.NewSessionTicket || Fail(TlsProblem.Protocol, UnexpectedMessage);
            }

            // A server may ask for a certificate before it shows its own.
            if (type == Handshake.CertificateRequest && _expected == Handshake.Certificate && !_wantsCertificate)
                return TakeCertificateRequest(message, body);
            if (type != _expected)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);
            switch (type)
            {
                case Handshake.ServerHello:
                    return TakeServerHello(message, body);
                case Handshake.EncryptedExtensions:
                    return TakeExtensions(message, body);
                case Handshake.Certificate:
                    return TakeCertificate(message, body);
                case Handshake.CertificateVerify:
                    return TakeCertificateVerify(message, body);
                default:
                    return TakeFinished(message, body);
            }
        }

        private bool TakeServerHello(byte[] message, WireReader body)
        {
            if (!body.TryReadNumber(2, out var version) || !body.TryRead(ClientHello.RandomBytes, out var random) || !body.TryReadVector(1, out var sessionId)
                || !body.TryReadNumber(2, out var suite) || !body.TryReadNumber(1, out var compression))
                return Fail(TlsProblem.Protocol, DecodeError);
            // A server of before 1.3 may stop here.
            WireReader extensions = default;
            if (body.IsAtEnd)
                return Fail(TlsProblem.OldVersion, ProtocolVersion);
            if (!body.TryReadVector(2, out extensions) || !body.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);

            var isRetry = random.Bytes.SequenceEqual(s_retry);
            var chosen = 0;
            WireReader share = default;
            WireReader cookie = default;
            var hasShare = false;
            var hasCookie = false;
            var hasUnknown = false;
            var seen = new List<int>();
            while (!extensions.IsAtEnd)
            {
                if (!TryReadExtension(ref extensions, seen, out var kind, out var value))
                    return false;
                if (kind == Handshake.SupportedVersions)
                {
                    if (!value.TryReadNumber(2, out chosen) || !value.IsAtEnd)
                        return Fail(TlsProblem.Protocol, DecodeError);
                }
                else if (kind == Handshake.KeyShare)
                {
                    share = value;
                    hasShare = true;
                }
                else if (kind == Handshake.Cookie && isRetry)
                {
                    cookie = value;
                    hasCookie = true;
                }
                else
                {
                    hasUnknown = true;                      // an older server has others here
                }
            }

            if (chosen == 0)
                return Fail(TlsProblem.OldVersion, ProtocolVersion);
            if (hasUnknown)
                return Fail(TlsProblem.Protocol, UnsupportedExtension);
            if (chosen != Handshake.Version13 || version != Handshake.LegacyVersion || compression != 0 || !sessionId.Bytes.SequenceEqual(_sessionId)
                || !CipherSuite.IsKnown(suite) || (_wasRetried && suite != _suite))
                return Fail(TlsProblem.Protocol, IllegalParameter);
            _suite = (ushort)suite;
            if (isRetry)
                return Retry(message, hasShare, hasCookie, cookie);

            if (!hasShare)
                return Fail(TlsProblem.Protocol, MissingExtension);
            if (!share.TryReadNumber(2, out var group) || !share.TryReadVector(2, out var key) || !share.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            var shared = group == Handshake.X25519 ? X25519.Agree(_privateKey, key.Bytes) : null;
            if (shared == null)
                return Fail(TlsProblem.Protocol, IllegalParameter);
            if (_handshake.Count != 0)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);    // what follows has to be encrypted
            _transcript.Append(message);
            _schedule = new KeySchedule(CipherSuite.Hash(_suite));
            _schedule.MixIn(shared);
            Array.Clear(shared, 0, shared.Length);
            Array.Clear(_privateKey, 0, _privateKey.Length);
            var hash = TranscriptHash();
            _clientSecret = _schedule.Derive("c hs traffic", hash);
            _serverSecret = _schedule.Derive("s hs traffic", hash);
            _reading = new RecordKeys(_suite, Copy(_serverSecret));
            if (!_wasRetried)
                SendChangeCipherSpec();
            _writing = new RecordKeys(_suite, Copy(_clientSecret));
            _expected = Handshake.EncryptedExtensions;
            return true;
        }

        // §4.1.4. There is no other group to ask for, so a server can only want its cookie back.
        private bool Retry(byte[] message, bool hasShare, bool hasCookie, WireReader cookie)
        {
            if (_wasRetried || _hello == null || _handshake.Count != 0)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);
            if (hasShare || !hasCookie)
                return Fail(TlsProblem.Protocol, IllegalParameter);
            if (!cookie.TryReadVector(2, out var value) || value.IsAtEnd || !cookie.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            if (value.Bytes.Length > RecordKeys.MaxContentBytes / 2)
                return Fail(TlsProblem.Protocol, IllegalParameter);     // it would not fit into a record with the rest
            _wasRetried = true;
            var first = TranscriptHash();
            _transcript.Clear();
            _transcript.AppendByte(Handshake.MessageHash);
            _transcript.AppendNumber(first.Length, 3);
            _transcript.Append(first);
            _transcript.Append(message);
            var second = _hello.Encode(value.Bytes);
            _transcript.Append(second);
            SendChangeCipherSpec();
            SendPlain(TlsRecord.Handshake, Handshake.LegacyVersion, second);
            return true;
        }

        private bool TakeExtensions(byte[] message, WireReader body)
        {
            if (!body.TryReadVector(2, out var extensions) || !body.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            var seen = new List<int>();
            while (!extensions.IsAtEnd)
            {
                if (!TryReadExtension(ref extensions, seen, out var kind, out var value))
                    return false;
                switch (kind)
                {
                    case Handshake.ServerNameExtension when _hasSentName:
                        if (!value.IsAtEnd)
                            return Fail(TlsProblem.Protocol, DecodeError);
                        break;
                    case Handshake.SupportedGroups:
                        break;                              // for the next time
                    case Handshake.Protocols when _protocols.Length != 0:
                        if (!value.TryReadVector(2, out var list) || !value.IsAtEnd || !list.TryReadVector(1, out var name) || !list.IsAtEnd)
                            return Fail(TlsProblem.Protocol, DecodeError);
                        Protocol = Certificate.Text(name.Bytes);
                        if (!WasOffered(Protocol))
                            return Fail(TlsProblem.Protocol, IllegalParameter);
                        break;
                    case var _ when _hello == null:
                        break;                              // a recorded client asked for more than this one does
                    default:
                        return Fail(TlsProblem.Protocol, UnsupportedExtension);
                }
            }

            _transcript.Append(message);
            _expected = Handshake.Certificate;
            return true;
        }

        private bool WasOffered(string protocol)
        {
            foreach (var each in _protocols)
            {
                if (each == protocol)
                    return true;
            }

            return false;
        }

        // There is none to give, and the answer says so. Whether that is enough is the server's to say.
        private bool TakeCertificateRequest(byte[] message, WireReader body)
        {
            if (!body.TryReadVector(1, out var context) || !context.IsAtEnd || !body.TryReadVector(2, out var extensions) || !body.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            var seen = new List<int>();
            while (!extensions.IsAtEnd)
            {
                if (!TryReadExtension(ref extensions, seen, out _, out _))
                    return false;
            }

            _wantsCertificate = true;
            _transcript.Append(message);
            return true;
        }

        private bool TakeCertificate(byte[] message, WireReader body)
        {
            if (!body.TryReadVector(1, out var context) || !context.IsAtEnd || !body.TryReadVector(3, out var list) || !body.IsAtEnd || list.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            var certificates = new List<byte[]>();
            while (!list.IsAtEnd)
            {
                if (!list.TryReadVector(3, out var certificate) || certificate.IsAtEnd || !list.TryReadVector(2, out var extensions))
                    return Fail(TlsProblem.Protocol, DecodeError);
                if (!extensions.IsAtEnd)
                    return Fail(TlsProblem.Protocol, UnsupportedExtension);     // none was asked for
                if (certificates.Count < CertificateChain.MaxCertificates)
                    certificates.Add(certificate.Bytes.ToArray());
            }

            CertificateProblem = _proof.Check(certificates);
            if (CertificateProblem != CertificateProblem.None)
            {
                return Fail(TlsProblem.Certificate, CertificateProblem switch
                {
                    CertificateProblem.NotTrusted => UnknownAuthority,
                    CertificateProblem.Expired or CertificateProblem.NotYetValid => CertificateExpired,
                    CertificateProblem.Malformed or CertificateProblem.BadSignature or CertificateProblem.NotAllowed => BadCertificate,
                    _ => CertificateUnknown,
                });
            }

            _transcript.Append(message);
            _expected = Handshake.CertificateVerify;
            return true;
        }

        private bool TakeCertificateVerify(byte[] message, WireReader body)
        {
            if (!body.TryReadNumber(2, out var scheme) || !body.TryReadVector(2, out var signature) || !body.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            if (!ClientHello.IsForHandshakes(scheme))
                return Fail(TlsProblem.Protocol, IllegalParameter);
            // §4.4.3
            var signed = new ByteQueue();
            signed.Extend(64).Fill((byte)' ');
            KeySchedule.AppendText(signed, "TLS 1.3, server CertificateVerify");
            signed.AppendByte(0);
            signed.Append(TranscriptHash());
            if (!_proof.Verifies((ushort)scheme, signed.Bytes, signature.Bytes))
                return Fail(TlsProblem.Damaged, DecryptError);
            _transcript.Append(message);
            _expected = Handshake.Finished;
            return true;
        }

        private bool TakeFinished(byte[] message, WireReader body)
        {
            var hash = CipherSuite.Hash(_suite);
            if (!ConstantTime.AreEqual(KeySchedule.FinishedTag(hash, _serverSecret, TranscriptHash()), body.Bytes))
                return Fail(TlsProblem.Damaged, DecryptError);
            if (_handshake.Count != 0)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);
            _transcript.Append(message);
            _schedule!.Advance();
            var transcriptHash = TranscriptHash();
            var clientSecret = _schedule.Derive("c ap traffic", transcriptHash);
            var serverSecret = _schedule.Derive("s ap traffic", transcriptHash);

            if (_wantsCertificate)
            {
                var none = new byte[] { Handshake.Certificate, 0, 0, 4, 0, 0, 0, 0 };
                _writing!.Seal(TlsRecord.Handshake, none, _outgoing);
                _transcript.Append(none);
            }

            var finished = new ByteQueue();
            finished.AppendByte(Handshake.Finished);
            finished.AppendNumber(Hashes.Bytes(hash), 3);
            finished.Append(KeySchedule.FinishedTag(hash, _clientSecret, TranscriptHash()));
            _writing!.Seal(TlsRecord.Handshake, finished.Bytes, _outgoing);

            _writing.Clear();
            _reading!.Clear();
            _writing = new RecordKeys(_suite, clientSecret);
            _reading = new RecordKeys(_suite, serverSecret);
            ForgetHandshake();
            _expected = 0;
            State = TlsState.Open;
            return true;
        }

        private bool TakeKeyUpdate(WireReader body)
        {
            if (!body.TryReadNumber(1, out var asks) || !body.IsAtEnd)
                return Fail(TlsProblem.Protocol, DecodeError);
            if (asks > 1)
                return Fail(TlsProblem.Protocol, IllegalParameter);
            if (_handshake.Count != 0 || ++_updates > MaxUpdatesInARow)
                return Fail(TlsProblem.Protocol, UnexpectedMessage);
            _reading!.Update();
            if (asks == 1 && !_hasFinishedWriting)
                UpdateWriting();
            return true;
        }

        private bool TryReadExtension(ref WireReader extensions, List<int> seen, out int kind, out WireReader value)
        {
            value = default;
            if (!extensions.TryReadNumber(2, out kind) || !extensions.TryReadVector(2, out value))
                return Fail(TlsProblem.Protocol, DecodeError);
            if (seen.Contains(kind))
                return Fail(TlsProblem.Protocol, IllegalParameter);
            seen.Add(kind);
            return true;
        }

        private void SendChangeCipherSpec()
        {
            if (_looksOlder)
                SendPlain(TlsRecord.ChangeCipherSpec, Handshake.LegacyVersion, new byte[] { 1 });
        }

        private byte[] TranscriptHash() => Hashes.Hash(CipherSuite.Hash(_suite), _transcript.Bytes);

        private static byte[] Copy(byte[] bytes) => new ReadOnlySpan<byte>(bytes).ToArray();
    }
}
