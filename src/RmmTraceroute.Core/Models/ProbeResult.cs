using System;
using System.Net;
using System.Net.NetworkInformation;

namespace RmmTraceroute.Core.Models
{
    /// <summary>
    /// The outcome of a single TTL-limited ICMP probe. Shape follows
    /// doc/ref/development-handoff.md section 19.1.
    ///
    /// A failed probe is still a result: <see cref="ErrorType"/> and <see cref="ErrorMessage"/>
    /// carry the failure as data so one bad probe cannot fault the batch (spec criterion 6).
    /// Raw exception objects are never retained and never serialized.
    /// </summary>
    public sealed class ProbeResult
    {
        /// <summary>
        /// The <see cref="ErrorType"/> recorded for a probe that had not completed when the global
        /// deadline elapsed. Not an exception type name — nothing failed. It marks a measurement
        /// that was cut short, which readers must not confuse with a local ICMP failure.
        /// </summary>
        public const string GlobalTimeoutErrorType = "GlobalTimeout";

        /// <summary>
        /// The <see cref="ErrorType"/> recorded for a probe that honoured a cancellation request
        /// before a reply arrived — Ctrl+C, or an RMM agent winding the process down. As with
        /// <see cref="GlobalTimeoutErrorType"/>, nothing failed and nothing was measured.
        /// </summary>
        public const string CancelledErrorType = "Cancelled";

        /// <summary>The TTL this probe was sent with.</summary>
        public int Ttl { get; set; }

        /// <summary>Sample index within this TTL. Discovery sends one probe per TTL, so 0.</summary>
        public int Sequence { get; set; }

        /// <summary>The address the probe was aimed at — always the run's destination.</summary>
        public IPAddress Destination { get; set; }

        /// <summary>The address that answered, or null if nothing did.</summary>
        public IPAddress Responder { get; set; }

        /// <summary>
        /// The raw <see cref="IPStatus"/> as reported by the platform, preserved rather than
        /// collapsed into a boolean (spec criterion 9). <see cref="IPStatus.TimedOut"/> is the
        /// value recorded for a silent hop.
        /// </summary>
        public IPStatus Status { get; set; }

        /// <summary>Round-trip time in milliseconds, or null when there was no reply.</summary>
        public long? RoundTripTimeMs { get; set; }

        /// <summary>UTC instant the probe was dispatched.</summary>
        public DateTime SentUtc { get; set; }

        /// <summary>UTC instant the probe completed, timed out, or failed.</summary>
        public DateTime CompletedUtc { get; set; }

        /// <summary>Exception type name when the probe failed outright, otherwise null.</summary>
        public string ErrorType { get; set; }

        /// <summary>Exception message when the probe failed outright, otherwise null.</summary>
        public string ErrorMessage { get; set; }
    }
}
