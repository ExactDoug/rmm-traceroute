using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Tests.Fakes;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Spec criterion 6: one probe failure does not fail the batch.
    ///
    /// The failure has to arrive as data. A raw exception escaping the sweep would take the whole
    /// run with it, and a route diagnostic that reports nothing because one hop misbehaved is
    /// exactly the outcome an RMM component cannot act on.
    /// </summary>
    public class ProbeFailureContainmentTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("203.0.113.9");

        [Fact]
        public async Task AProbeRaisingPingExceptionBecomesAStructuredRecordAndTheRunCompletes()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1))
                .At(4, ScriptedReply.Success(Destination, ttl => 1))
                .ThrowsAt(2, () => new PingException("An exception occurred during a Ping request."));

            RouteDiscoveryResult result = await DiscoverAsync(probe);

            // The run finished and still found the destination.
            Assert.True(result.DestinationReached);
            Assert.Equal(4, result.DestinationTtl);
            Assert.False(result.TimedOutGlobally);

            // The failure is at its own TTL, as data.
            ProbeResult failed = Assert.Single(result.Hops.Single(h => h.Ttl == 2).Probes);
            Assert.Equal("PingException", failed.ErrorType);
            Assert.Equal("An exception occurred during a Ping request.", failed.ErrorMessage);
            Assert.Equal(IPStatus.Unknown, failed.Status);
            Assert.Null(failed.Responder);
            Assert.Null(failed.RoundTripTimeMs);

            // Its neighbours are untouched — no faulted aggregate swallowed the batch.
            Assert.Equal(
                IPAddress.Parse("10.0.0.1"),
                Assert.Single(result.Hops.Single(h => h.Ttl == 1).Responders));
            Assert.Equal(
                IPAddress.Parse("10.0.0.3"),
                Assert.Single(result.Hops.Single(h => h.Ttl == 3).Responders));
        }

        [Fact]
        public async Task TheInnermostExceptionIsRecordedBecauseThatIsTheOneCarryingDetail()
        {
            // How local ICMP failures actually surface: PingException wrapping a SocketException,
            // where the outer message is the generic "An exception occurred during a Ping request."
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1))
                .ThrowsAt(1, () => new PingException(
                    "An exception occurred during a Ping request.",
                    new SocketException((int)SocketError.AccessDenied)));

            RouteDiscoveryResult result = await DiscoverAsync(probe);

            ProbeResult failed = Assert.Single(result.Hops.Single(h => h.Ttl == 1).Probes);
            Assert.Equal("SocketException", failed.ErrorType);
            Assert.False(string.IsNullOrEmpty(failed.ErrorMessage));
        }

        [Fact]
        public async Task EveryProbeFailingIsStillAResultRatherThanAThrownException()
        {
            var probe = new ScriptedIcmpProbe(
                ScriptedReply.Throws(() => new PingException("nothing worked")));

            RouteDiscoveryResult result = await DiscoverAsync(probe);

            Assert.Equal(4, result.Hops.Count);
            Assert.All(
                result.Hops.SelectMany(h => h.Probes),
                p => Assert.Equal("PingException", p.ErrorType));
            Assert.False(result.DestinationReached);
        }

        private static Task<RouteDiscoveryResult> DiscoverAsync(ScriptedIcmpProbe probe)
        {
            var options = new RouteDiscoveryOptions
            {
                MaxHops = 4,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 0,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 0,
            };

            return new RouteDiscoveryService(probe)
                .DiscoverAsync("example.invalid", Destination, options, CancellationToken.None);
        }
    }
}
