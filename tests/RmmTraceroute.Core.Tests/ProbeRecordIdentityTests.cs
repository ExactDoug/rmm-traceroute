using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;
using RmmTraceroute.Core.Tests.Fakes;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Codex finding on PR #3, round 3: where a probe sat in the sweep is the service's fact, not
    /// the probe's.
    ///
    /// <see cref="IIcmpProbe.SendAsync"/> takes no sequence parameter, so <c>SystemPingProbe</c>
    /// can only ever report <c>Sequence = 0</c> — it genuinely does not know which sample of the
    /// TTL it is. With <c>--probes-per-hop</c> above 1 that made every record at a hop serialize
    /// as <c>sequence: 0</c>, so a consumer could not tell the three samples apart (spec
    /// criterion 9). The existing fakes hide it by numbering attempts internally, which is exactly
    /// what the real probe cannot do.
    ///
    /// The service already carries the TTL and sequence alongside each dispatched task for the
    /// failure paths. It has to stamp them on the success path too.
    /// </summary>
    public class ProbeRecordIdentityTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("203.0.113.9");

        [Fact]
        public async Task EverySampleAtAHopGetsItsOwnSequenceNumber()
        {
            var options = new RouteDiscoveryOptions
            {
                MaxHops = 3,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 0,
                ProbesPerTtl = 3,
                GlobalTimeoutSeconds = 0,
            };

            RouteDiscoveryResult result = await new RouteDiscoveryService(new InstantIcmpProbe())
                .DiscoverAsync("example.invalid", Destination, options, CancellationToken.None);

            foreach (HopDiscoveryResult hop in result.Hops)
            {
                Assert.Equal(
                    new[] { 0, 1, 2 },
                    hop.Probes.Select(p => p.Sequence).OrderBy(s => s).ToArray());

                // And the TTL each record claims is the TTL it was dispatched for.
                Assert.All(hop.Probes, p => Assert.Equal(hop.Ttl, p.Ttl));
            }
        }
    }
}
