using System;
using System.Collections.Generic;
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
        private readonly Dictionary<int, ScriptedReply> _script;
        private readonly ScriptedReply _default;

        public ScriptedIcmpProbe(ScriptedReply defaultReply)
        {
            _script = new Dictionary<int, ScriptedReply>();
            _default = defaultReply;
        }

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

            DateTime sentUtc = DateTime.UtcNow;
            int delayMs = reply.IsSilent ? timeoutMs : reply.LatencyMs(ttl);

            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);

            return new ProbeResult
            {
                Ttl = ttl,
                Sequence = 0,
                Destination = destination,
                Responder = reply.IsSilent ? null : reply.Responder(ttl),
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
        private readonly Func<int, IPAddress> _responder;
        private readonly Func<int, int> _latency;

        private ScriptedReply(IPStatus status, Func<int, IPAddress> responder, Func<int, int> latency, bool isSilent)
        {
            Status = status;
            _responder = responder;
            _latency = latency;
            IsSilent = isSilent;
        }

        public IPStatus Status { get; private set; }

        /// <summary>True when this TTL never answers and the probe must burn the full timeout.</summary>
        public bool IsSilent { get; private set; }

        public IPAddress Responder(int ttl)
        {
            return _responder == null ? null : _responder(ttl);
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
                ttl => IPAddress.Parse("10.0.0." + ttl.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                latencyMs,
                false);
        }

        /// <summary>The destination itself answering.</summary>
        public static ScriptedReply Success(IPAddress destination, Func<int, int> latencyMs)
        {
            return new ScriptedReply(IPStatus.Success, ttl => destination, latencyMs, false);
        }

        /// <summary>A hop that generates no ICMP error at all.</summary>
        public static ScriptedReply Silent()
        {
            return new ScriptedReply(IPStatus.TimedOut, null, ttl => 0, true);
        }
    }
}
