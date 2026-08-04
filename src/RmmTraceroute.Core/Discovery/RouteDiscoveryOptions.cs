namespace RmmTraceroute.Core.Discovery
{
    /// <summary>
    /// Tunables for one discovery sweep. Defaults are the handoff's section 20.1 recommendations.
    ///
    /// Validation of caller-supplied values — range checks and the probe budget — happens in
    /// pre-flight before any probe is sent (spec criteria 16 and 20), not here.
    /// </summary>
    public sealed class RouteDiscoveryOptions
    {
        public RouteDiscoveryOptions()
        {
            MaxHops = 30;
            PerProbeTimeoutMs = 1200;
            DispatchSpacingMs = 50;
            ProbesPerTtl = 1;
            PayloadBytes = 32;
            GlobalTimeoutSeconds = 0;
        }

        /// <summary>Highest TTL to test. Probes are sent for TTL 1 through this value.</summary>
        public int MaxHops { get; set; }

        /// <summary>How long a single probe waits for a reply before it is recorded timed out.</summary>
        public int PerProbeTimeoutMs { get; set; }

        /// <summary>
        /// Delay between successive dispatches. A small stagger reduces burstiness and the chance
        /// of tripping ICMP policing without making the sweep sequential (handoff section 20.3).
        /// </summary>
        public int DispatchSpacingMs { get; set; }

        /// <summary>
        /// Probes sent at each TTL. One is enough to find the path; more than one is what exposes
        /// a TTL answering from several addresses (spec criterion 4). This is the
        /// <c>samples_per_hop</c> term in the criterion 20 budget.
        /// </summary>
        public int ProbesPerTtl { get; set; }

        /// <summary>Echo payload size in bytes.</summary>
        public int PayloadBytes { get; set; }

        /// <summary>
        /// Overall wall-clock ceiling for the sweep, or 0 for none. Zero is the Milestone 1
        /// default: every probe already carries its own timeout and they run concurrently, so the
        /// sweep is bounded regardless. The full global-timeout contract — partial results, the
        /// timeout warning, no unobserved task exception — is spec criterion 8, in Phase 2.
        /// </summary>
        public int GlobalTimeoutSeconds { get; set; }
    }
}
