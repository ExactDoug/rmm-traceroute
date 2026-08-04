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
    /// Acceptance criteria 1, 2 and 4 — the rules that decide what the route actually was.
    /// </summary>
    public sealed class RouteDiscoveryServiceTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("192.0.2.10");

        private static RouteDiscoveryOptions Options(int maxHops)
        {
            return new RouteDiscoveryOptions
            {
                MaxHops = maxHops,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 0,
                PayloadBytes = 32,
            };
        }

        private static Task<RouteDiscoveryResult> DiscoverAsync(
            ScriptedIcmpProbe probe, RouteDiscoveryOptions options)
        {
            return new RouteDiscoveryService(probe)
                .DiscoverAsync("192.0.2.10", Destination, options, CancellationToken.None);
        }

        /// <summary>
        /// Criterion 1. The destination answers at TTL 3 and again at TTL 4; the TTL 4 reply was
        /// already in flight and is not a fourth hop.
        /// </summary>
        [Fact]
        public async Task TheReportedDestinationTtlIsTheLowestOneThatSucceeded()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 5));
            probe.At(3, ScriptedReply.Success(Destination, ttl => 5));
            probe.At(4, ScriptedReply.Success(Destination, ttl => 5));

            RouteDiscoveryResult result = await DiscoverAsync(probe, Options(4));

            Assert.True(result.DestinationReached);
            Assert.Equal(3, result.DestinationTtl);

            HopDiscoveryResult third = result.Hops.Single(h => h.Ttl == 3);
            HopDiscoveryResult fourth = result.Hops.Single(h => h.Ttl == 4);

            Assert.True(third.DestinationReached);
            Assert.False(third.IsPostDestinationResponse);

            // Present, and explicitly labelled as what it is rather than counted as a hop.
            Assert.True(fourth.DestinationReached);
            Assert.True(fourth.IsPostDestinationResponse);
        }

        /// <summary>
        /// Criterion 2. A silent TTL between two responding ones is recorded as a timeout, changes
        /// nothing about the destination TTL, and produces no claim of forwarding loss.
        /// </summary>
        [Fact]
        public async Task ASilentTtlIsPreservedAndChangesNothingElse()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 5));
            probe.SilentAt(2);
            probe.At(4, ScriptedReply.Success(Destination, ttl => 5));

            RouteDiscoveryResult result = await DiscoverAsync(probe, Options(4));

            HopDiscoveryResult silent = result.Hops.Single(h => h.Ttl == 2);
            Assert.Equal(IPStatus.TimedOut, Assert.Single(silent.Probes).Status);
            Assert.Empty(silent.Responders);
            Assert.False(silent.DestinationReached);

            // The neighbours are unaffected, and so is the answer.
            Assert.Equal(ScriptedReply.Router(1), Assert.Single(result.Hops.Single(h => h.Ttl == 1).Responders));
            Assert.Equal(ScriptedReply.Router(3), Assert.Single(result.Hops.Single(h => h.Ttl == 3).Responders));
            Assert.Equal(4, result.DestinationTtl);

            // Nothing in the run's own output characterises the silence as loss. Findings arrive
            // in Phase 5; until then the only guard is that nothing is said at all.
            Assert.Empty(result.Warnings);
        }

        /// <summary>
        /// Criterion 4. Two probes at one TTL answer from different routers, as an ECMP-balanced
        /// hop does. Both are retained; neither overwrites the other.
        /// </summary>
        [Fact]
        public async Task BothRespondersAtOneTtlAreRetained()
        {
            IPAddress first = IPAddress.Parse("10.9.9.1");
            IPAddress second = IPAddress.Parse("10.9.9.2");

            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 5));
            probe.At(2, ScriptedReply.TtlExpiredFrom(new[] { first, second }, ttl => 5));

            RouteDiscoveryOptions options = Options(3);
            options.ProbesPerTtl = 2;

            RouteDiscoveryResult result = await DiscoverAsync(probe, options);

            HopDiscoveryResult hop = result.Hops.Single(h => h.Ttl == 2);
            Assert.Equal(2, hop.Probes.Count);
            Assert.Equal(2, hop.Responders.Count);
            Assert.Contains(hop.Responders, a => a.Equals(first));
            Assert.Contains(hop.Responders, a => a.Equals(second));
        }

        /// <summary>
        /// A TTL answering twice from the same address lists that address once, so criterion 4's
        /// retention rule does not turn into duplicate noise.
        /// </summary>
        [Fact]
        public async Task ARepeatedResponderIsListedOnce()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 5));

            RouteDiscoveryOptions options = Options(2);
            options.ProbesPerTtl = 3;

            RouteDiscoveryResult result = await DiscoverAsync(probe, options);

            HopDiscoveryResult hop = result.Hops.Single(h => h.Ttl == 1);
            Assert.Equal(3, hop.Probes.Count);
            Assert.Equal(ScriptedReply.Router(1), Assert.Single(hop.Responders));
        }

        /// <summary>A destination that never answers is reported as not reached, not as an error.</summary>
        [Fact]
        public async Task AnUnreachableDestinationIsReportedAsNotReached()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 5));

            RouteDiscoveryResult result = await DiscoverAsync(probe, Options(5));

            Assert.False(result.DestinationReached);
            Assert.Null(result.DestinationTtl);
            Assert.Equal(5, result.Hops.Count);
        }
    }
}
