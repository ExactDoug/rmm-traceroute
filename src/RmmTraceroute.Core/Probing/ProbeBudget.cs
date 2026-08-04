using System.Globalization;

namespace RmmTraceroute.Core.Probing
{
    /// <summary>
    /// The probe volume a configuration would produce, and whether it is allowed.
    ///
    /// Acceptance criterion 20: two hard ceilings, checked in pre-flight. Exceeding either is an
    /// execution failure and <b>zero probes are sent</b>. Values are never silently clamped and
    /// there is no override flag — an escape hatch on a safety limit is how the limit stops
    /// existing (doc/decisions.md).
    ///
    /// The ceilings protect data quality before they protect anyone's bandwidth: routers
    /// rate-limit ICMP error generation, so probing harder returns more apparent loss that is a
    /// measurement artifact — precisely the misreading this tool exists to prevent.
    /// </summary>
    public sealed class ProbeBudget
    {
        /// <summary>Hard ceiling on ICMP probes per invocation.</summary>
        public const int MaximumTotalProbes = 1000;

        /// <summary>Hard ceiling on sustained dispatch rate, in probes per second.</summary>
        public const double MaximumProbesPerSecond = 25.0;

        private ProbeBudget(int totalProbes, double probesPerSecond, string breach)
        {
            TotalProbes = totalProbes;
            ProbesPerSecond = probesPerSecond;
            BreachMessage = breach;
        }

        /// <summary>
        /// Computed as <c>(hops_analyzed x samples_per_hop) + destination_samples +
        /// tcp_attempts</c>. The last two terms are zero until Phases 3 and 6.
        /// </summary>
        public int TotalProbes { get; private set; }

        /// <summary>Sustained dispatch rate implied by the inter-probe interval.</summary>
        public double ProbesPerSecond { get; private set; }

        /// <summary>Null when the plan is within both ceilings.</summary>
        public string BreachMessage { get; private set; }

        /// <summary>True when the run may proceed.</summary>
        public bool IsWithinBudget
        {
            get { return BreachMessage == null; }
        }

        /// <summary>
        /// Evaluates a planned run. Called before the first probe, never after.
        /// </summary>
        /// <param name="hops">TTL positions to be probed.</param>
        /// <param name="samplesPerHop">Probes at each TTL.</param>
        /// <param name="destinationSamples">Independent destination pings. Zero in Milestone 1.</param>
        /// <param name="tcpAttempts">TCP connect attempts. Zero in Milestone 1.</param>
        /// <param name="interProbeIntervalMs">Delay between successive dispatches.</param>
        public static ProbeBudget Evaluate(
            int hops,
            int samplesPerHop,
            int destinationSamples,
            int tcpAttempts,
            int interProbeIntervalMs)
        {
            int total = (hops * samplesPerHop) + destinationSamples + tcpAttempts;

            // Probes are dispatched one per interval, so the interval alone sets the sustained
            // rate. A zero interval is an unbounded burst, which is what the ceiling exists to
            // refuse.
            double rate = interProbeIntervalMs > 0
                ? 1000.0 / interProbeIntervalMs
                : double.PositiveInfinity;

            if (total > MaximumTotalProbes)
            {
                return new ProbeBudget(total, rate, string.Format(
                    CultureInfo.InvariantCulture,
                    "Probe budget exceeded: this run would send {0} probes, above the ceiling of {1}. "
                        + "Reduce --max-hops or --probes-per-hop. No probes were sent.",
                    total,
                    MaximumTotalProbes));
            }

            if (rate > MaximumProbesPerSecond)
            {
                return new ProbeBudget(total, rate, string.Format(
                    CultureInfo.InvariantCulture,
                    "Probe rate exceeded: a spacing of {0} ms sustains {1} probes/sec, above the "
                        + "ceiling of {2}. Increase --spacing-ms to at least {3} ms. No probes were sent.",
                    interProbeIntervalMs,
                    FormatRate(rate),
                    MaximumProbesPerSecond,
                    MinimumSpacingMs));
            }

            return new ProbeBudget(total, rate, null);
        }

        /// <summary>
        /// The smallest dispatch spacing the rate ceiling permits: 40 ms, for 25 probes/sec.
        /// Note that this is above the handoff's suggested lower bound of 25 ms; the ratified
        /// ceiling governs.
        /// </summary>
        public static int MinimumSpacingMs
        {
            get { return (int)(1000.0 / MaximumProbesPerSecond); }
        }

        /// <summary>
        /// How hard the network was probed, reported for compliant runs so a reader can weigh the
        /// result against the effort that produced it (spec criterion 20).
        /// </summary>
        public string Describe()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "Probe budget: {0} of {1} probes, {2} of {3} probes/sec.",
                TotalProbes,
                MaximumTotalProbes,
                FormatRate(ProbesPerSecond),
                MaximumProbesPerSecond);
        }

        private static string FormatRate(double rate)
        {
            return double.IsInfinity(rate)
                ? "unbounded"
                : rate.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
