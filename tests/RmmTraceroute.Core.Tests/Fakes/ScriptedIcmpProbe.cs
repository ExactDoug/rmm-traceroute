using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

namespace RmmTraceroute.Core.Tests.Fakes
{
    /// <summary>
    /// A deterministic <see cref="IIcmpProbe"/> whose reply for each TTL is scripted by the test.
    /// No live traffic ever leaves the machine (doc/spec.md, "Verification approach").
    ///
    /// Latency is honoured with a real delay, because the timing criteria are about elapsed wall
    /// clock: a fake that returned instantly could not tell a concurrent sweep from a sequential
    /// one.
    /// </summary>
    public sealed class ScriptedIcmpProbe : IIcmpProbe
    {
        private readonly Dictionary<int, ScriptedReply> _script = new Dictionary<int, ScriptedReply>();
        private readonly Dictionary<int, int> _attempts = new Dictionary<int, int>();
        private readonly object _gate = new object();
        private readonly ScriptedReply _default;

        public ScriptedIcmpProbe(ScriptedReply defaultReply)
        {
            _default = defaultReply;
        }

        /// <summary>Total probes this fake was asked to send. Used to assert the probe budget.</summary>
        public int SendCount { get; private set; }

        /// <summary>Scripts the reply for one TTL, overriding the default.</summary>
        public ScriptedIcmpProbe At(int ttl, ScriptedReply reply)
        {
            _script[ttl] = reply;
            return this;
        }

        /// <summary>
        /// Scripts a TTL that never answers. The probe consumes the full per-probe timeout and
        /// reports <see cref="IPStatus.TimedOut"/> — a silent hop, not a failure.
        /// </summary>
        public ScriptedIcmpProbe SilentAt(int ttl)
        {
            return At(ttl, ScriptedReply.Silent());
        }

        /// <summary>
        /// Scripts a TTL whose probe raises instead of answering — the criterion 6 case. A real
        /// <see cref="IIcmpProbe"/> is not supposed to let an exception escape, which is exactly
        /// why the batch has to survive one that does.
        /// </summary>
        public ScriptedIcmpProbe ThrowsAt(int ttl, Func<Exception> fault)
        {
            return At(ttl, ScriptedReply.Throws(fault));
        }

        public async Task<ProbeResult> SendAsync(
            IPAddress destination,
            int ttl,
            int timeoutMs,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            ScriptedReply reply;
            if (!_script.TryGetValue(ttl, out reply))
            {
                reply = _default;
            }

            int attempt;
            lock (_gate)
            {
                SendCount++;
                int previous;
                attempt = _attempts.TryGetValue(ttl, out previous) ? previous : 0;
                _attempts[ttl] = attempt + 1;
            }

            DateTime sentUtc = DateTime.UtcNow;
            int delayMs = reply.IsSilent ? timeoutMs : reply.LatencyMs(ttl);

            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);

            if (reply.IsFault)
            {
                throw reply.Fault();
            }

            return new ProbeResult
            {
                Ttl = ttl,
                Sequence = attempt,
                Destination = destination,
                Responder = reply.IsSilent ? null : reply.Responder(ttl, attempt),
                Status = reply.IsSilent ? IPStatus.TimedOut : reply.Status,
                RoundTripTimeMs = reply.IsSilent ? (long?)null : delayMs,
                SentUtc = sentUtc,
                CompletedUtc = DateTime.UtcNow,
            };
        }
    }

    /// <summary>What a scripted probe answers at one TTL, and how long it takes to answer.</summary>
    public sealed class ScriptedReply
    {
        private readonly Func<int, int, IPAddress> _responder;
        private readonly Func<int, int> _latency;
        private readonly Func<Exception> _fault;

        private ScriptedReply(
            IPStatus status,
            Func<int, int, IPAddress> responder,
            Func<int, int> latency,
            bool isSilent,
            Func<Exception> fault)
        {
            Status = status;
            _responder = responder;
            _latency = latency;
            IsSilent = isSilent;
            _fault = fault;
        }

        /// <summary>True when this TTL raises rather than answering.</summary>
        public bool IsFault
        {
            get { return _fault != null; }
        }

        /// <summary>The exception this TTL raises.</summary>
        public Exception Fault()
        {
            return _fault();
        }

        public IPStatus Status { get; private set; }

        /// <summary>True when this TTL never answers and the probe must burn the full timeout.</summary>
        public bool IsSilent { get; private set; }

        /// <summary>The address answering the given attempt at the given TTL.</summary>
        public IPAddress Responder(int ttl, int attempt)
        {
            return _responder == null ? null : _responder(ttl, attempt);
        }

        public int LatencyMs(int ttl)
        {
            return _latency(ttl);
        }

        /// <summary>An intermediate router answering Time Exceeded from 10.0.0.&lt;ttl&gt;.</summary>
        public static ScriptedReply TtlExpired(Func<int, int> latencyMs)
        {
            return new ScriptedReply(
                IPStatus.TtlExpired,
                (ttl, attempt) => Router(ttl),
                latencyMs,
                false,
                null);
        }

        /// <summary>
        /// A TTL whose successive probes answer from different addresses, as an ECMP-balanced hop
        /// does (spec criterion 4).
        /// </summary>
        public static ScriptedReply TtlExpiredFrom(IPAddress[] responders, Func<int, int> latencyMs)
        {
            return new ScriptedReply(
                IPStatus.TtlExpired,
                (ttl, attempt) => responders[attempt % responders.Length],
                latencyMs,
                false,
                null);
        }

        /// <summary>The destination itself answering.</summary>
        public static ScriptedReply Success(IPAddress destination, Func<int, int> latencyMs)
        {
            return new ScriptedReply(
                IPStatus.Success, (ttl, attempt) => destination, latencyMs, false, null);
        }

        /// <summary>A hop that generates no ICMP error at all.</summary>
        public static ScriptedReply Silent()
        {
            return new ScriptedReply(IPStatus.TimedOut, null, ttl => 0, true, null);
        }

        /// <summary>A TTL whose probe raises instead of answering (spec criterion 6).</summary>
        public static ScriptedReply Throws(Func<Exception> fault)
        {
            return new ScriptedReply(IPStatus.Unknown, null, ttl => 0, false, fault);
        }

        /// <summary>The synthetic router address for a TTL: 10.0.0.&lt;ttl&gt;.</summary>
        public static IPAddress Router(int ttl)
        {
            return IPAddress.Parse("10.0.0." + ttl.ToString(CultureInfo.InvariantCulture));
        }
    }
}
