using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Tests.Fakes;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Handoff section 32.3: cancellation stops the run without discarding what it already
    /// measured. Ctrl+C is the interactive case; an RMM agent winding a component down is the one
    /// that actually happens in production.
    /// </summary>
    public class CancellationTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("203.0.113.9");

        [Fact]
        public async Task CancellingMidRunStopsDispatchAndKeepsWhatWasMeasured()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                // 40 ms between dispatches, cancelled after ~120 ms: some TTLs go out, most never
                // do. Latency is 1 ms, so the ones dispatched have answered by then.
                var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1));
                var options = new RouteDiscoveryOptions
                {
                    MaxHops = 30,
                    PerProbeTimeoutMs = 200,
                    DispatchSpacingMs = 40,
                    ProbesPerTtl = 1,
                    GlobalTimeoutSeconds = 0,
                };

                cancellation.CancelAfter(120);

                RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                    .DiscoverAsync("example.invalid", Destination, options, cancellation.Token);

                Assert.True(result.Cancelled);
                Assert.False(result.TimedOutGlobally);
                Assert.Contains(
                    result.Warnings,
                    w => w.IndexOf("cancelled", StringComparison.OrdinalIgnoreCase) >= 0);

                // It stopped early rather than sweeping all 30 TTLs.
                Assert.True(
                    result.Hops.Count < 30,
                    "Cancellation should stop dispatch; got " + result.Hops.Count + " hops.");

                // And what it did measure is intact — a partial route, not an empty one.
                Assert.NotEmpty(result.Hops);
                Assert.Contains(
                    result.Hops.SelectMany(h => h.Probes),
                    p => p.ErrorType == null && p.Responder != null);
            }
        }

        /// <summary>
        /// A token already cancelled before the first probe. Nothing is sent, nothing is measured,
        /// and the caller still gets a result object rather than an exception.
        /// </summary>
        [Fact]
        public async Task ARunCancelledBeforeItStartsSendsNothingAndStillReturnsAResult()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();

                var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1));
                var options = new RouteDiscoveryOptions
                {
                    MaxHops = 10,
                    PerProbeTimeoutMs = 200,
                    DispatchSpacingMs = 40,
                    ProbesPerTtl = 1,
                };

                RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                    .DiscoverAsync("example.invalid", Destination, options, cancellation.Token);

                Assert.True(result.Cancelled);
                Assert.Equal(0, probe.SendCount);
                Assert.Empty(result.Hops);
                Assert.False(result.DestinationReached);
            }
        }
    }
}
