using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// Scenario G (handoff section 53), spec criterion 8: with probes that never complete, the run
    /// ends at the global deadline, keeps what it did measure, says so, and leaves no unobserved
    /// task exception behind.
    ///
    /// The last clause is the one worth a test. The first three are observable in a second; an
    /// unobserved task exception is not observable at all until the finalizer runs, which in
    /// production is during shutdown, in an RMM component, with no one watching.
    /// </summary>
    public class GlobalTimeoutLifecycleTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("203.0.113.9");

        [Fact]
        public async Task GlobalTimeoutEndsTheRunKeepsPartialResultsAndObservesAbandonedProbes()
        {
            string marker = "RMMTR-SCENARIO-G-" + Guid.NewGuid().ToString("N");
            var unobserved = new List<string>();

            EventHandler<UnobservedTaskExceptionEventArgs> onUnobserved = (sender, e) =>
            {
                // The event is process-wide and xUnit runs classes in parallel, so only this
                // test's own faults are counted; everything else is left alone.
                if (e.Exception == null || e.Exception.ToString().IndexOf(marker, StringComparison.Ordinal) < 0)
                {
                    return;
                }

                lock (unobserved)
                {
                    unobserved.Add(e.Exception.ToString());
                }

                // Observed now, so the escaped exception cannot go on to tear down another test.
                e.SetObserved();
            };

            TaskScheduler.UnobservedTaskException += onUnobserved;
            try
            {
                // TTLs 3, 4 and 5 never answer and never time out; 1, 2 and 6 answer immediately.
                var probe = new HangingIcmpProbe(marker, 3, 4, 5);
                var options = new RouteDiscoveryOptions
                {
                    MaxHops = 6,
                    PerProbeTimeoutMs = 200,
                    DispatchSpacingMs = 0,
                    ProbesPerTtl = 1,
                    GlobalTimeoutSeconds = 1,
                };

                var stopwatch = Stopwatch.StartNew();
                RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                    .DiscoverAsync("hanging.invalid", Destination, options, CancellationToken.None);
                stopwatch.Stop();

                // 1. The deadline terminates the run rather than the probes doing so.
                Assert.True(
                    stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                    "Discovery should end at the 1s global deadline; took " + stopwatch.Elapsed);

                // 2. Partial results survive. Criterion 12 depends on this: a global timeout that
                //    still produced usable hop data is exit 1, not 13.
                Assert.Equal(
                    new[] { 1, 2, 3, 4, 5, 6 },
                    result.Hops.Select(h => h.Ttl).ToArray());

                HopDiscoveryResult answered = result.Hops.Single(h => h.Ttl == 2);
                Assert.Equal(IPAddress.Parse("10.0.0.2"), Assert.Single(answered.Responders));
                Assert.Null(Assert.Single(answered.Probes).ErrorType);

                // A TTL that was probed but never answered before the deadline is recorded as a
                // truncated measurement, not silently dropped and not confused with a silent hop
                // (handoff section 32.2).
                HopDiscoveryResult truncated = result.Hops.Single(h => h.Ttl == 3);
                Assert.Empty(truncated.Responders);
                Assert.Equal(
                    ProbeResult.GlobalTimeoutErrorType,
                    Assert.Single(truncated.Probes).ErrorType);

                // 3. The run says it was cut short.
                Assert.Contains(
                    result.Warnings,
                    w => w.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0);

                // 4. Nothing was left unobserved. The abandoned probes fault only now — after the
                //    deadline, as a real send abandoned mid-flight would.
                probe.FaultAndReleasePending();

                CollectAndFinalize();

                lock (unobserved)
                {
                    Assert.True(
                        unobserved.Count == 0,
                        "Abandoned probe tasks reached the finalizer unobserved: "
                            + string.Join(Environment.NewLine, unobserved.ToArray()));
                }
            }
            finally
            {
                TaskScheduler.UnobservedTaskException -= onUnobserved;
            }
        }

        /// <summary>
        /// Forces the finalizer to run the abandoned tasks. Repeated because a task freed during
        /// one pass is only finalized on the next.
        /// </summary>
        private static void CollectAndFinalize()
        {
            for (int pass = 0; pass < 3; pass++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }
}
