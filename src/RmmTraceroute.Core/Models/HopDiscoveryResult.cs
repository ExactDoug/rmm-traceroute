using System.Collections.Generic;
using System.Net;

namespace RmmTraceroute.Core.Models
{
    /// <summary>
    /// Everything observed at one TTL position. Shape follows
    /// doc/ref/development-handoff.md section 19.2.
    ///
    /// A TTL that produced no reply is still present here, carrying a timed-out
    /// <see cref="ProbeResult"/>, because a silent hop is a recorded observation and not an
    /// inference about forwarding (spec criterion 2).
    /// </summary>
    public sealed class HopDiscoveryResult
    {
        public HopDiscoveryResult()
        {
            Probes = new List<ProbeResult>();
            Responders = new List<IPAddress>();
        }

        /// <summary>The TTL this hop position corresponds to.</summary>
        public int Ttl { get; set; }

        /// <summary>Every probe sent at this TTL, in send order.</summary>
        public List<ProbeResult> Probes { get; set; }

        /// <summary>
        /// Distinct addresses that answered at this TTL. More than one is normal under ECMP and
        /// both are retained; neither overwrites the other (spec criterion 4).
        /// </summary>
        public List<IPAddress> Responders { get; set; }

        /// <summary>True when the run's destination itself answered at this TTL.</summary>
        public bool DestinationReached { get; set; }

        /// <summary>
        /// True when the destination answered here but at a TTL above
        /// <see cref="RouteDiscoveryResult.DestinationTtl"/>. Such a reply was already in flight
        /// when the destination was reached and is not an additional hop (spec criterion 1).
        /// </summary>
        public bool IsPostDestinationResponse { get; set; }
    }
}
