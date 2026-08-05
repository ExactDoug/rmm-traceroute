using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace RmmTraceroute.Core.Models
{
    /// <summary>
    /// The result of one route-discovery run. Shape follows
    /// doc/ref/development-handoff.md section 19.3, plus
    /// <see cref="ResolvedCandidates"/>, which spec criterion 5 requires be recorded.
    /// </summary>
    public sealed class RouteDiscoveryResult
    {
        public RouteDiscoveryResult()
        {
            Hops = new List<HopDiscoveryResult>();
            ResolvedCandidates = new List<IPAddress>();
            Warnings = new List<string>();
        }

        /// <summary>The target exactly as the caller supplied it.</summary>
        public string RequestedTarget { get; set; }

        /// <summary>
        /// The single address probed for the whole run. Resolution happens once and this value
        /// never changes mid-run (spec criterion 5).
        /// </summary>
        public IPAddress DestinationAddress { get; set; }

        /// <summary>Address family of <see cref="DestinationAddress"/>. IPv4 in Milestone 1.</summary>
        public AddressFamily AddressFamily { get; set; }

        /// <summary>Other addresses resolution returned but the run did not probe.</summary>
        public List<IPAddress> ResolvedCandidates { get; set; }

        /// <summary>True when any probe reached the destination.</summary>
        public bool DestinationReached { get; set; }

        /// <summary>
        /// The <em>lowest</em> TTL at which the destination answered, or null if it never did.
        /// Higher-TTL destination replies do not extend this (spec criterion 1).
        /// </summary>
        public int? DestinationTtl { get; set; }

        /// <summary>The highest TTL dispatched in this run.</summary>
        public int MaximumTtlTested { get; set; }

        /// <summary>Wall-clock duration of the discovery sweep.</summary>
        public TimeSpan Elapsed { get; set; }

        /// <summary>UTC instant the sweep began.</summary>
        public DateTime StartedUtc { get; set; }

        /// <summary>UTC instant the sweep ended, whether it finished or hit the deadline.</summary>
        public DateTime CompletedUtc { get; set; }

        /// <summary>
        /// True when the global deadline ended the sweep before every probe settled. The hops
        /// present are still real observations — whether that is an execution failure depends on
        /// whether any survived, not on the timeout itself (spec criteria 8 and 12).
        /// </summary>
        public bool TimedOutGlobally { get; set; }

        /// <summary>
        /// True when the run was cancelled before it finished — Ctrl+C, or the host winding down.
        /// Like a global timeout, it truncates the measurement without invalidating what was
        /// already observed (handoff section 32.3).
        /// </summary>
        public bool Cancelled { get; set; }

        /// <summary>Per-TTL observations, ordered by TTL.</summary>
        public List<HopDiscoveryResult> Hops { get; set; }

        /// <summary>
        /// Run-level warnings — a global timeout, a clamped value. These describe the run, never
        /// an accusation that a particular router is defective.
        /// </summary>
        public List<string> Warnings { get; set; }
    }
}
