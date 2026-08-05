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

                // 4. The abandoned probes were told to stop. Found live: without this, an
                //    in-flight Ping survives to process exit, the runtime fails during shutdown,
                //    and the process returns a code outside both ratified bands — a run that
                //    measured 16 hops and reported exit 0 in its own JSON exited 5.
                Assert.True(
                    probe.EveryHangingProbeWasToldToStop,
                    "Probes still in flight at the deadline must be cancelled, not merely dropped.");

                // 5. Nothing was left unobserved. The abandoned probes fault only now — after the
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
        /// The deadline is measured from the start of the run, not from the end of dispatch.
        ///
        /// Found live rather than in a test: a 30-hop sweep at the default 50 ms spacing spends
        /// 1.5s staggering its sends, and a deadline started after that let a `--global-timeout-
        /// seconds 1` run take 1.87s and report no timeout at all. A ceiling that quietly means
        /// "one second plus however long dispatch took" is not a ceiling.
        /// </summary>
        [Fact]
        public async Task TheDeadlineRunsFromTheStartOfTheRunNotTheEndOfDispatch()
        {
            // Dispatch alone would take 30 x 100 ms = 3s, well past the 1s deadline.
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1));
            var options = new RouteDiscoveryOptions
            {
                MaxHops = 30,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 100,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 1,
            };

            var stopwatch = Stopwatch.StartNew();
            RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                .DiscoverAsync("slow.invalid", Destination, options, CancellationToken.None);
            stopwatch.Stop();

            Assert.True(result.TimedOutGlobally, "The 1s deadline should have won.");
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(2),
                "The run should end near the 1s deadline; took " + stopwatch.Elapsed);

            // Dispatch stopped too, rather than continuing to probe a run nobody is awaiting.
            Assert.True(probe.SendCount < 30, "Dispatch should stop at the deadline; sent " + probe.SendCount);
            Assert.NotEmpty(result.Hops);
        }

        /// <summary>
        /// Codex finding on PR #3: a probe that settles during the cleanup grace must still be
        /// reported as outstanding at the deadline.
        ///
        /// The deadline cancels the run's probes and waits 250 ms for them. A real
        /// <c>SystemPingProbe</c> honours that by returning a completed <c>Cancelled</c> record, so
        /// by the time <c>Summarize</c> runs the task has run to completion — and a service that
        /// decides "did this finish?" by re-reading task state afterwards concludes nothing was
        /// outstanding. The run then reports "0 of 6 probes did not complete" while also reporting
        /// that it timed out, and the probe records say a cancellation happened rather than that
        /// the deadline cut the measurement short (doc/decisions.md 2026-08-04 item 1).
        ///
        /// Whether a probe was outstanding is a fact about the instant the deadline fired, so it
        /// has to be captured then.
        /// </summary>
        [Fact]
        public async Task ProbesThatSettleDuringTheCleanupGraceAreStillReportedAsCutShort()
        {
            // TTLs 3, 4 and 5 hang until cancelled, then complete promptly — the real probe's
            // behaviour, and the behaviour scenario G's never-completing fake cannot produce.
            var probe = new HangingIcmpProbe("RMMTR-CLEANUP-" + Guid.NewGuid().ToString("N"), 3, 4, 5)
            {
                CompletesOnCancellation = true,
            };

            var options = new RouteDiscoveryOptions
            {
                MaxHops = 6,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 0,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 1,
            };

            RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                .DiscoverAsync("hanging.invalid", Destination, options, CancellationToken.None);

            Assert.True(result.TimedOutGlobally, "The 1s deadline should have won.");

            // The three hanging TTLs are truncated measurements, not cancellations and not
            // observations about those hops.
            foreach (int ttl in new[] { 3, 4, 5 })
            {
                ProbeResult cut = Assert.Single(result.Hops.Single(h => h.Ttl == ttl).Probes);
                Assert.Equal(ProbeResult.GlobalTimeoutErrorType, cut.ErrorType);
                Assert.Null(cut.Responder);
            }

            // The TTLs that answered before the deadline are untouched.
            Assert.Null(Assert.Single(result.Hops.Single(h => h.Ttl == 2).Probes).ErrorType);

            // And the warning counts what was actually outstanding rather than re-reading task
            // state after the cleanup grace has let those tasks finish.
            Assert.Contains(result.Warnings, w => w.IndexOf("3 of 6 probes", StringComparison.Ordinal) >= 0);
        }

        /// <summary>
        /// Codex finding on PR #3: the dispatch stagger must not outlive the deadline.
        ///
        /// Dispatch checks the budget before each send, but the delay between sends was unbounded,
        /// so a run could sit inside a single <c>Task.Delay(spacing)</c> long after its ceiling had
        /// passed. At the 50 ms default the overrun is invisible; <c>--spacing-ms</c> is a caller
        /// option, and a ceiling that can be exceeded by an unrelated option is not a ceiling
        /// (doc/decisions.md 2026-08-04 item 4).
        /// </summary>
        [Fact]
        public async Task TheDispatchStaggerCannotOutliveTheDeadline()
        {
            // One 5s stagger between sends against a 1s ceiling: the delay alone would overrun it
            // five-fold.
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1));
            var options = new RouteDiscoveryOptions
            {
                MaxHops = 4,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 5000,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 1,
            };

            var stopwatch = Stopwatch.StartNew();
            RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                .DiscoverAsync("slow.invalid", Destination, options, CancellationToken.None);
            stopwatch.Stop();

            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(3),
                "The run must end at its 1s ceiling, not after a full 5s stagger; took "
                    + stopwatch.Elapsed);
            Assert.True(result.TimedOutGlobally, "The 1s deadline should have won.");
        }

        /// <summary>
        /// Codex finding on PR #3: <c>maximumTtlTested</c> must report what was tested.
        ///
        /// The field was initialized from <c>--max-hops</c> before dispatch and never corrected,
        /// so a run cut short after four sends still claimed to have tested thirty TTLs. A
        /// consumer reading the JSON cannot tell a TTL that was probed and stayed silent from one
        /// that was never probed at all — the same distinction doc/decisions.md 2026-08-04 item 1
        /// exists to preserve, one level up.
        /// </summary>
        [Fact]
        public async Task MaximumTtlTestedReportsWhatWasActuallyDispatched()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1));
            var options = new RouteDiscoveryOptions
            {
                MaxHops = 30,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 100,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 1,
            };

            RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                .DiscoverAsync("slow.invalid", Destination, options, CancellationToken.None);

            Assert.True(result.TimedOutGlobally, "The 1s deadline should have won.");
            Assert.True(result.MaximumTtlTested < 30, "Fewer than 30 TTLs were dispatched.");
            Assert.Equal(result.Hops.Max(h => h.Ttl), result.MaximumTtlTested);
        }

        /// <summary>
        /// Codex finding on PR #3, round 2: the timeout warning must not contradict itself.
        ///
        /// A run can hit its ceiling with nothing outstanding — the deadline is spent staggering
        /// dispatch, and every probe that was sent has already answered. That is a real and
        /// deterministic outcome, not a race, and the run is still partial because the TTLs above
        /// the last one dispatched were never probed at all. Saying "0 of 10 probes did not
        /// complete and the results are partial" states a contradiction and tells a technician
        /// nothing about which half of it to believe.
        ///
        /// Probes that settle between the deadline firing and the run giving up keep their
        /// measurements — a reply that genuinely arrived is data, and discarding it would be the
        /// worse error. So the count can legitimately be zero, and the wording has to survive it.
        /// </summary>
        [Fact]
        public async Task ATimeoutWithNothingOutstandingSaysSoRatherThanReportingZeroOfN()
        {
            // Replies are already complete when the probe returns, so nothing can be in flight
            // whatever the runner is doing; the 1s ceiling is consumed entirely by the 100 ms
            // stagger. A probe with real flight time would make "nothing outstanding" a coin toss
            // under load, and this test is about the case where that count is certainly zero.
            var probe = new InstantIcmpProbe();
            var options = new RouteDiscoveryOptions
            {
                MaxHops = 30,
                PerProbeTimeoutMs = 200,
                DispatchSpacingMs = 100,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 1,
            };

            RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                .DiscoverAsync("slow.invalid", Destination, options, CancellationToken.None);

            // Codex finding on PR #3, round 3: dispatch stopping at the deadline is a timeout in
            // its own right. Whether the probes that did go out came back is a separate question,
            // and when they all have, the sweep otherwise looks complete — a run that stopped at
            // TTL 10 of 30 would report no timeout, no warning, and a route that simply ends.
            // That is the silent truncation the per-probe records exist to prevent, one level up.
            Assert.True(result.TimedOutGlobally, "The 1s deadline should have won.");
            Assert.True(
                result.MaximumTtlTested < options.MaxHops,
                "Dispatch should have stopped short of --max-hops.");

            // Every probe that was dispatched answered, so none is recorded as cut short.
            Assert.DoesNotContain(
                result.Hops.SelectMany(h => h.Probes),
                p => p.ErrorType == ProbeResult.GlobalTimeoutErrorType);

            // The warning must therefore not claim any probe failed to complete. Asserted on the
            // phrase rather than on "0 of", which a legitimate "10 of 10" also contains.
            string warning = Assert.Single(result.Warnings);
            Assert.DoesNotContain("probes did not complete", warning, StringComparison.Ordinal);
            Assert.Contains("timeout", warning, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("never tested", warning, StringComparison.Ordinal);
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
