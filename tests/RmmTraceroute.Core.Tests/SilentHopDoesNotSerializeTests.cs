using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Tests.Fakes;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Acceptance criterion 3 — a silent hop does not serialize the run.
    ///
    /// This is the criterion that proves the project's core premise: tracert stalls at a silent
    /// hop because it probes TTLs in order, and a diagnostic that stalls is useless to RMM
    /// automation. doc/plan.md names this as the test to write first and watch fail.
    /// </summary>
    public sealed class SilentHopDoesNotSerializeTests
    {
        private const int MaxHops = 30;
        private const int PerProbeTimeoutMs = 1000;
        private const int DispatchSpacingMs = 10;
        private const int SilentTtl = 7;
        private const int DestinationTtl = 22;

        /// <summary>
        /// The bound from criterion 3: (max TTL x dispatch spacing) + per-probe timeout + 1s.
        /// </summary>
        private static readonly TimeSpan Bound =
            TimeSpan.FromMilliseconds((MaxHops * DispatchSpacingMs) + PerProbeTimeoutMs + 1000);

        /// <summary>
        /// Per-hop reply latency, rising with distance the way a real path does: about 11 ms at
        /// the first hop to about 185 ms at the far end.
        ///
        /// The spacing is deliberately 10 ms rather than the 50 ms default. At the default,
        /// dispatch spacing alone accounts for 1.5s of the 3.7s bound and a sequential run slips
        /// under it, so the criterion's own formula would not discriminate. At 10 ms the bound is
        /// 2.3s: a concurrent sweep finishes in roughly 1.1s and a sequential one takes roughly
        /// 4.2s. The criterion is unchanged — only parameters that let it bite were chosen.
        /// </summary>
        private static int HopLatencyMs(int ttl)
        {
            return 5 + (6 * ttl);
        }

        [Fact]
        public async Task OneSilentHopDoesNotPushTheRunPastTheElapsedBound()
        {
            RouteDiscoveryResult result = await RunDiscoveryAsync().ConfigureAwait(false);

            Assert.True(
                result.Elapsed < Bound,
                string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "Discovery took {0:F0} ms against a bound of {1:F0} ms. A single silent hop "
                        + "serialized the run.",
                    result.Elapsed.TotalMilliseconds,
                    Bound.TotalMilliseconds));
        }

        /// <summary>
        /// Guards the assertion above from passing for the wrong reason: a run that finished fast
        /// by dropping the silent TTL would satisfy the time bound while violating criterion 2.
        /// </summary>
        [Fact]
        public async Task TheSilentHopIsStillRecordedAsAnExplicitTimeout()
        {
            RouteDiscoveryResult result = await RunDiscoveryAsync().ConfigureAwait(false);

            HopDiscoveryResult silent = result.Hops.SingleOrDefault(h => h.Ttl == SilentTtl);
            Assert.NotNull(silent);

            ProbeResult probe = Assert.Single(silent.Probes);
            Assert.Equal(IPStatus.TimedOut, probe.Status);
            Assert.Null(probe.Responder);
            Assert.Null(probe.RoundTripTimeMs);
        }

        private static async Task<RouteDiscoveryResult> RunDiscoveryAsync()
        {
            IPAddress destination = IPAddress.Parse("192.0.2.10");

            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(HopLatencyMs));
            probe.SilentAt(SilentTtl);
            for (int ttl = DestinationTtl; ttl <= MaxHops; ttl++)
            {
                probe.At(ttl, ScriptedReply.Success(destination, HopLatencyMs));
            }

            var options = new RouteDiscoveryOptions
            {
                MaxHops = MaxHops,
                PerProbeTimeoutMs = PerProbeTimeoutMs,
                DispatchSpacingMs = DispatchSpacingMs,
                PayloadBytes = 32,
            };

            var service = new RouteDiscoveryService(probe);

            // The service reports its own elapsed time, but measure independently as well so a
            // service that mis-measures cannot report its way past the bound.
            var stopwatch = Stopwatch.StartNew();
            RouteDiscoveryResult result = await service
                .DiscoverAsync("192.0.2.10", destination, options, CancellationToken.None)
                .ConfigureAwait(false);
            stopwatch.Stop();

            Assert.True(
                result.Elapsed <= stopwatch.Elapsed,
                "Reported elapsed time exceeded the wall clock, so it is not measuring the run.");

            return result;
        }
    }
}
