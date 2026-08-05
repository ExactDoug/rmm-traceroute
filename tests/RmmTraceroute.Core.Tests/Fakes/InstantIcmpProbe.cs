using System;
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
    /// A probe that has already answered by the time it returns: every send hands back an
    /// already-completed task.
    ///
    /// <see cref="ScriptedIcmpProbe"/> honours latency with a real delay, which is what makes the
    /// timing criteria testable — but it also means a probe can still be in flight when the
    /// deadline arrives, and under a loaded runner that is a coin toss. Tests about what happens
    /// when *nothing* is outstanding need that to be a certainty rather than a likelihood, so this
    /// fake removes the flight time entirely.
    ///
    /// It also reports <c>Sequence = 0</c> for every send, as the real probe does and must:
    /// <see cref="IIcmpProbe.SendAsync"/> takes no sequence parameter, so nothing in the contract
    /// tells it which sample of the TTL it is.
    /// </summary>
    public sealed class InstantIcmpProbe : IIcmpProbe
    {
        private int _sendCount;

        /// <summary>Total probes this fake was asked to send.</summary>
        public int SendCount
        {
            get { return Volatile.Read(ref _sendCount); }
        }

        public Task<ProbeResult> SendAsync(
            IPAddress destination,
            int ttl,
            int timeoutMs,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sendCount);

            DateTime now = DateTime.UtcNow;
            return Task.FromResult(new ProbeResult
            {
                Ttl = ttl,
                Sequence = 0,
                Destination = destination,
                Responder = ScriptedReply.Router(ttl),
                Status = IPStatus.TtlExpired,
                RoundTripTimeMs = 1,
                SentUtc = now,
                CompletedUtc = now,
            });
        }

        /// <summary>The synthetic router address for a TTL, matching the scripted fake's scheme.</summary>
        public static IPAddress Router(int ttl)
        {
            return IPAddress.Parse("10.0.0." + ttl.ToString(CultureInfo.InvariantCulture));
        }
    }
}
