using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

namespace RmmTraceroute.Core.Discovery
{
    /// <summary>
    /// Discovers the route to an already-resolved destination by probing TTL 1..MaxHops
    /// concurrently. Resolution is the caller's job and happens exactly once per run
    /// (spec criterion 5); this type never resolves anything.
    ///
    /// Every probe is dispatched before any reply is awaited, staggered by the configured
    /// spacing. That is what keeps a silent hop from serializing the run (spec criterion 3):
    /// a TTL that never answers costs one per-probe timeout in parallel with every other TTL,
    /// not one timeout added to the total.
    /// </summary>
    public sealed class RouteDiscoveryService
    {
        /// <summary>
        /// How long a run that hit its deadline waits for the abandoned probes to tear themselves
        /// down before returning anyway.
        /// </summary>
        private static readonly TimeSpan CleanupGrace = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// The floor below which a remaining budget counts as spent, because <c>Task.Delay</c>
        /// resolves to whole milliseconds and anything smaller becomes a delay of zero.
        /// </summary>
        private static readonly TimeSpan OneMillisecond = TimeSpan.FromMilliseconds(1);

        private readonly IIcmpProbe _probe;

        public RouteDiscoveryService(IIcmpProbe probe)
        {
            if (probe == null)
            {
                throw new ArgumentNullException("probe");
            }

            _probe = probe;
        }

        public async Task<RouteDiscoveryResult> DiscoverAsync(
            string requestedTarget,
            IPAddress destination,
            RouteDiscoveryOptions options,
            CancellationToken cancellationToken)
        {
            if (destination == null)
            {
                throw new ArgumentNullException("destination");
            }

            if (options == null)
            {
                throw new ArgumentNullException("options");
            }

            var result = new RouteDiscoveryResult
            {
                RequestedTarget = requestedTarget,
                DestinationAddress = destination,
                AddressFamily = destination.AddressFamily,
                MaximumTtlTested = options.MaxHops,
            };

            var payload = new byte[options.PayloadBytes];
            result.StartedUtc = DateTime.UtcNow;

            // The deadline runs from here, not from the end of dispatch. Dispatch is not free —
            // at the default 50 ms spacing a 30-hop sweep spends 1.5s just staggering sends — so
            // a deadline started afterwards would silently be a deadline plus that stagger.
            var stopwatch = Stopwatch.StartNew();
            TimeSpan? budget = options.GlobalTimeoutSeconds > 0
                ? TimeSpan.FromSeconds(options.GlobalTimeoutSeconds)
                : (TimeSpan?)null;

            List<DispatchedProbe> dispatched;
            bool completed;

            // Probes are given a token the service owns, linked to the caller's. The deadline
            // cancels it, which is the only way to reach an in-flight Ping and tear it down:
            // net48 cannot cancel SendPingAsync, so the probe has to be told to stop itself.
            // Leaving one mid-send until process exit makes the runtime fail during shutdown,
            // and the process then exits with a code outside the ratified bands.
            using (var runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                DispatchOutcome dispatch = await DispatchAsync(
                    destination, options, payload, stopwatch, budget, runCancellation.Token)
                    .ConfigureAwait(false);
                dispatched = dispatch.Probes;

                bool awaited = await AwaitWithDeadlineAsync(
                    dispatched, stopwatch, budget, runCancellation).ConfigureAwait(false);

                // Dispatch stopping at the deadline is a timeout in its own right, whether or not
                // the probes that did go out came back. When they all have, the sweep otherwise
                // looks complete: a run that stopped at TTL 10 of 30 would report no timeout, no
                // warning, and a route that simply ends — the silent truncation the per-probe
                // GlobalTimeout records exist to prevent, one level up.
                completed = awaited && !dispatch.StoppedAtDeadline;
            }

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;
            result.CompletedUtc = DateTime.UtcNow;

            // What was tested is what was dispatched, not what was configured. A run cut short
            // after four sends that still reported thirty would make a TTL that was probed
            // indistinguishable from one that never was — the same distinction the per-probe
            // GlobalTimeout record exists to preserve, one level up.
            result.MaximumTtlTested = dispatched.Count > 0 ? dispatched.Max(d => d.Ttl) : 0;

            if (!completed)
            {
                // Partial results are a result (spec criterion 12): a global timeout that still
                // produced usable hop data is not an execution failure.
                //
                // The count comes from the snapshot taken when the deadline fired, not from task
                // state read now. Cancelling the probes lets most of them settle inside the
                // cleanup grace, so re-reading state here would report that nothing was
                // outstanding in the very run that timed out.
                int outstanding = dispatched.Count(d => d.OutstandingAtDeadline);
                result.TimedOutGlobally = true;

                // Nothing outstanding is a real outcome, not a bug and not only a race: a ceiling
                // spent staggering dispatch expires with every probe that was sent already
                // answered. The run is still partial, because the TTLs above the last one
                // dispatched were never probed at all — but saying "0 of 10 probes did not
                // complete and the results are partial" states a contradiction and leaves a
                // technician no way to tell which half to believe.
                //
                // A probe that settles between the deadline firing and this method resuming keeps
                // its measurement rather than being relabelled: the reply genuinely arrived, and
                // discarding real data to make the count tidier is the worse error. So the count
                // can legitimately be zero and the wording has to survive it.
                result.Warnings.Add(outstanding > 0
                    ? string.Format(
                        CultureInfo.InvariantCulture,
                        "Global timeout of {0}s elapsed; {1} of {2} probes did not complete and "
                            + "the results are partial.",
                        options.GlobalTimeoutSeconds,
                        outstanding,
                        dispatched.Count)
                    : string.Format(
                        CultureInfo.InvariantCulture,
                        "Global timeout of {0}s elapsed after {1} of {2} TTLs were probed; every "
                            + "probe sent did complete, but the remaining TTLs were never tested "
                            + "and the results are partial.",
                        options.GlobalTimeoutSeconds,
                        result.MaximumTtlTested,
                        options.MaxHops));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                // Ctrl+C, or the host winding the process down. What was measured before the
                // request arrived is still a real observation (handoff section 32.3).
                result.Cancelled = true;
                result.Warnings.Add(
                    "The run was cancelled before it finished; results are partial.");
            }

            Summarize(result, dispatched, destination);
            return result;
        }

        /// <summary>
        /// Starts every probe, staggered by the dispatch spacing, and returns their tasks without
        /// awaiting any reply. The stagger reduces burstiness and the chance of tripping ICMP
        /// policing (handoff section 20.3); it does not make the sweep sequential.
        /// </summary>
        private async Task<DispatchOutcome> DispatchAsync(
            IPAddress destination,
            RouteDiscoveryOptions options,
            byte[] payload,
            Stopwatch stopwatch,
            TimeSpan? budget,
            CancellationToken cancellationToken)
        {
            var dispatched = new List<DispatchedProbe>(options.MaxHops);

            int probesPerTtl = options.ProbesPerTtl < 1 ? 1 : options.ProbesPerTtl;
            int total = options.MaxHops * probesPerTtl;
            int sent = 0;

            for (int ttl = 1; ttl <= options.MaxHops; ttl++)
            {
                for (int sequence = 0; sequence < probesPerTtl; sequence++)
                {
                    // Sending a probe whose reply can no longer be awaited is pure noise on the
                    // client link, so dispatch stops at the deadline as well as on cancellation.
                    // The two are reported apart: a cancelled run says so on its own, while a
                    // deadline that truncates dispatch is the only evidence that the TTLs above
                    // this one were never tested.
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return DispatchOutcome.Stopped(dispatched, false);
                    }

                    if (budget.HasValue && stopwatch.Elapsed >= budget.Value)
                    {
                        return DispatchOutcome.Stopped(dispatched, true);
                    }

                    // The TTL and sequence are recorded alongside the task rather than read back
                    // off its result, because a probe that faults or never settles has no result
                    // to read and still has to be reported at its own TTL (spec criteria 6 and 8).
                    dispatched.Add(new DispatchedProbe(
                        ttl,
                        sequence,
                        destination,
                        _probe.SendAsync(
                            destination, ttl, options.PerProbeTimeoutMs, payload, cancellationToken)));
                    sent++;

                    bool isLast = sent == total;
                    if (!isLast && options.DispatchSpacingMs > 0)
                    {
                        // The stagger is bounded by whatever is left of the deadline. Checking the
                        // budget before each send is not enough on its own: the wait between sends
                        // would still run to completion, so a run could sit inside one delay long
                        // after its ceiling had passed. At the 50 ms default that overrun is
                        // invisible, but --spacing-ms is a caller option, and a ceiling that an
                        // unrelated option can exceed is not a ceiling.
                        TimeSpan delay = TimeSpan.FromMilliseconds(options.DispatchSpacingMs);
                        if (budget.HasValue)
                        {
                            TimeSpan remaining = budget.Value - stopwatch.Elapsed;

                            // Under a millisecond counts as spent. Task.Delay resolves to whole
                            // milliseconds, so a sub-millisecond remainder becomes a delay of zero
                            // and the loop can fire several more probes back to back in the last
                            // fraction of a millisecond — a burst, which is the one thing the
                            // stagger exists to prevent (spec criterion 20).
                            if (remaining < OneMillisecond)
                            {
                                return DispatchOutcome.Stopped(dispatched, true);
                            }

                            if (remaining < delay)
                            {
                                delay = remaining;
                            }
                        }

                        try
                        {
                            await Task.Delay(delay, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // Stop dispatching, but still await what is already in flight below so
                            // no probe task is left unobserved.
                            return DispatchOutcome.Stopped(dispatched, false);
                        }
                    }
                }
            }

            return DispatchOutcome.Complete(dispatched);
        }

        /// <summary>
        /// Awaits every dispatched probe, bounded by the global deadline if one is configured.
        /// Returns false when the deadline won.
        ///
        /// .NET Framework 4.8 has no cancellation-token overload of <c>SendPingAsync</c>
        /// (spec criterion 19), so the deadline is a <c>Task.WhenAny</c> race rather than a
        /// token passed down. Losing that race means probes are still in flight when this
        /// returns, and an abandoned send can fault long afterwards — so every task is handed
        /// to an observing continuation before returning, whether it has settled or not. An
        /// exception nobody observes is rethrown from the finalizer thread, which in an RMM
        /// component happens during shutdown with no one watching (spec criterion 8).
        /// </summary>
        private static async Task<bool> AwaitWithDeadlineAsync(
            List<DispatchedProbe> dispatched,
            Stopwatch stopwatch,
            TimeSpan? budget,
            CancellationTokenSource runCancellation)
        {
            Task all = Task.WhenAll(dispatched.Select(d => d.Task));
            bool completed;

            TimeSpan remaining = budget.HasValue ? budget.Value - stopwatch.Elapsed : TimeSpan.Zero;

            if (!budget.HasValue)
            {
                await SuppressAsync(all).ConfigureAwait(false);
                completed = true;
            }
            else if (remaining <= TimeSpan.Zero)
            {
                // The deadline was already spent during dispatch. Nothing is awaited, but every
                // task is still observed below.
                completed = false;
            }
            else
            {
                using (var deadlineCancellation = new CancellationTokenSource())
                {
                    Task deadline = Task.Delay(remaining, deadlineCancellation.Token);

                    Task winner = await Task.WhenAny(all, deadline).ConfigureAwait(false);
                    deadlineCancellation.Cancel();

                    completed = ReferenceEquals(winner, all);
                    if (completed)
                    {
                        await SuppressAsync(all).ConfigureAwait(false);
                    }
                }
            }

            if (!completed)
            {
                // Record which probes were still in flight *before* anything is cancelled.
                // Whether a probe was outstanding is a fact about the instant the deadline fired,
                // and cancelling is what destroys the evidence: a real probe honours the token by
                // returning a completed record, so a moment later these tasks have all run to
                // completion and nothing looks outstanding at all.
                foreach (DispatchedProbe probe in dispatched)
                {
                    probe.OutstandingAtDeadline = !probe.Task.IsCompleted;
                }

                // Tell every probe still in flight to stop, then give it a bounded moment to do
                // so (handoff section 32.3, step 4). Bounded because the point of the deadline is
                // that the run ends: cleanup must not become a second, open-ended wait.
                runCancellation.Cancel();
                await SuppressAsync(Task.WhenAny(all, Task.Delay(CleanupGrace))).ConfigureAwait(false);
            }

            Observe(all);
            foreach (DispatchedProbe probe in dispatched)
            {
                Observe(probe.Task);
            }

            return completed;
        }

        /// <summary>
        /// Awaits a task for completion only. A faulting probe is a structured record, not a
        /// thrown exception (spec criterion 6): <see cref="Summarize"/> reads only the tasks that
        /// ran to completion, so one bad probe must not take the batch with it — even if a future
        /// <see cref="IIcmpProbe"/> implementation lets an exception escape.
        /// </summary>
        private static async Task SuppressAsync(Task task)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Deliberately swallowed; awaiting is itself the act of observing.
            }
        }

        /// <summary>
        /// Attaches a continuation that reads the task's exception, so a fault arriving after this
        /// run has returned is still observed rather than reaching the finalizer.
        /// </summary>
        private static void Observe(Task task)
        {
            task.ContinueWith(
                t =>
                {
                    if (t.IsFaulted)
                    {
                        Exception ignored = t.Exception;
                        GC.KeepAlive(ignored);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        /// <summary>
        /// Turns completed probes into per-TTL hops and applies the lowest-TTL rule.
        /// </summary>
        private static void Summarize(
            RouteDiscoveryResult result,
            List<DispatchedProbe> dispatched,
            IPAddress destination)
        {
            // Every dispatched probe produces a record, including the ones that failed and the
            // ones still in flight when the deadline expired. Dropping them would silently
            // shorten the route and make a TTL that was probed indistinguishable from one that
            // never was (spec criteria 6 and 8, handoff section 32.2).
            List<ProbeResult> probes = dispatched
                .Select(d => d.ToResult())
                .OrderBy(p => p.Ttl)
                .ThenBy(p => p.Sequence)
                .ToList();

            foreach (IGrouping<int, ProbeResult> group in probes.GroupBy(p => p.Ttl).OrderBy(g => g.Key))
            {
                var hop = new HopDiscoveryResult { Ttl = group.Key };

                foreach (ProbeResult probe in group)
                {
                    hop.Probes.Add(probe);

                    // Both addresses are kept when a TTL answers from more than one responder,
                    // which is normal under ECMP (spec criterion 4).
                    if (probe.Responder != null && !hop.Responders.Any(a => a.Equals(probe.Responder)))
                    {
                        hop.Responders.Add(probe.Responder);
                    }

                    if (IsDestinationReply(probe, destination))
                    {
                        hop.DestinationReached = true;
                    }
                }

                result.Hops.Add(hop);
            }

            ApplyLowestTtlRule(result);
        }

        /// <summary>
        /// The reported hop count is the lowest TTL at which the destination answered. Replies
        /// from the destination at higher TTLs were already in flight when it was reached and are
        /// marked as post-destination responses, not counted as further hops (spec criterion 1).
        /// </summary>
        private static void ApplyLowestTtlRule(RouteDiscoveryResult result)
        {
            HopDiscoveryResult first = result.Hops
                .Where(h => h.DestinationReached)
                .OrderBy(h => h.Ttl)
                .FirstOrDefault();

            if (first == null)
            {
                result.DestinationReached = false;
                result.DestinationTtl = null;
                return;
            }

            result.DestinationReached = true;
            result.DestinationTtl = first.Ttl;

            foreach (HopDiscoveryResult hop in result.Hops)
            {
                hop.IsPostDestinationResponse = hop.DestinationReached && hop.Ttl > first.Ttl;
            }
        }

        private static bool IsDestinationReply(ProbeResult probe, IPAddress destination)
        {
            return probe.Status == IPStatus.Success
                && probe.Responder != null
                && probe.Responder.Equals(destination);
        }

        /// <summary>
        /// What dispatch produced, and why it stopped.
        ///
        /// The reason matters because a sweep truncated by the deadline can otherwise look like a
        /// complete one: if every probe that went out has already answered, the awaited race is
        /// won by the probes and nothing else records that the remaining TTLs were never tested.
        /// Cancellation is reported separately because a cancelled run already says so.
        /// </summary>
        private sealed class DispatchOutcome
        {
            private DispatchOutcome(List<DispatchedProbe> probes, bool stoppedAtDeadline)
            {
                Probes = probes;
                StoppedAtDeadline = stoppedAtDeadline;
            }

            public List<DispatchedProbe> Probes { get; private set; }

            /// <summary>True when the global deadline, not the TTL range, ended dispatch.</summary>
            public bool StoppedAtDeadline { get; private set; }

            public static DispatchOutcome Complete(List<DispatchedProbe> probes)
            {
                return new DispatchOutcome(probes, false);
            }

            public static DispatchOutcome Stopped(List<DispatchedProbe> probes, bool atDeadline)
            {
                return new DispatchOutcome(probes, atDeadline);
            }
        }

        /// <summary>
        /// One in-flight probe, paired with the TTL and sequence it was sent for.
        ///
        /// <see cref="ToResult"/> is what makes criteria 6 and 8 hold at the service level rather
        /// than only inside <c>SystemPingProbe</c>: a faulted task becomes a structured failure
        /// record, and one that never settled becomes a global-timeout record. Neither is allowed
        /// to escape as an exception, and neither is allowed to simply vanish from the route.
        /// </summary>
        private sealed class DispatchedProbe
        {
            private readonly DateTime _sentUtc;

            public DispatchedProbe(int ttl, int sequence, IPAddress destination, Task<ProbeResult> task)
            {
                Ttl = ttl;
                Sequence = sequence;
                Destination = destination;
                Task = task;
                _sentUtc = DateTime.UtcNow;
            }

            public int Ttl { get; private set; }

            public int Sequence { get; private set; }

            public IPAddress Destination { get; private set; }

            public Task<ProbeResult> Task { get; private set; }

            /// <summary>
            /// True when this probe had not settled at the instant the global deadline fired.
            /// Set once, there, and never recomputed — see the comment at the assignment.
            /// </summary>
            public bool OutstandingAtDeadline { get; set; }

            public ProbeResult ToResult()
            {
                // A probe the deadline cut short is a truncated measurement whatever it managed to
                // report afterwards. Honouring the cancellation it was sent during cleanup makes
                // it *complete*, not *measured*, and recording it as a cancellation would name the
                // service's own teardown rather than the reason the run ended
                // (doc/decisions.md 2026-08-04 item 1).
                if (Task.Status == TaskStatus.RanToCompletion && !OutstandingAtDeadline)
                {
                    // The probe reports what it measured; the service owns where that measurement
                    // sat in the sweep. IIcmpProbe.SendAsync takes no sequence parameter, so the
                    // real probe can only ever say 0 — with --probes-per-hop above 1 that made
                    // every sample at a hop indistinguishable in the JSON (spec criterion 9).
                    // These three fields are already carried alongside the task for the failure
                    // paths; the success path has to agree with them.
                    ProbeResult measured = Task.Result;
                    measured.Ttl = Ttl;
                    measured.Sequence = Sequence;
                    measured.Destination = Destination;
                    return measured;
                }

                var result = new ProbeResult
                {
                    Ttl = Ttl,
                    Sequence = Sequence,
                    Destination = Destination,
                    Responder = null,
                    Status = IPStatus.Unknown,
                    RoundTripTimeMs = null,
                    SentUtc = _sentUtc,
                    CompletedUtc = DateTime.UtcNow,
                };

                if (OutstandingAtDeadline)
                {
                    // Checked ahead of the fault and cancellation branches: an abandoned send that
                    // faults afterwards is faulting because it was abandoned, and naming that
                    // exception would describe the teardown instead of the deadline that caused
                    // it. Nothing was measured either way.
                    result.ErrorType = ProbeResult.GlobalTimeoutErrorType;
                    result.ErrorMessage =
                        "The probe had not completed when the global timeout elapsed. This is a "
                            + "truncated measurement, not an observation about this hop.";
                    return result;
                }

                if (Task.IsFaulted)
                {
                    // The innermost exception carries the useful detail. The exception object
                    // itself is never retained and never serialized (spec criterion 6).
                    Exception root = Task.Exception.GetBaseException();
                    while (root.InnerException != null)
                    {
                        root = root.InnerException;
                    }

                    result.ErrorType = root.GetType().Name;
                    result.ErrorMessage = root.Message;
                    return result;
                }

                if (Task.IsCanceled)
                {
                    result.ErrorType = ProbeResult.CancelledErrorType;
                    result.ErrorMessage =
                        "The probe was cancelled before a reply arrived. This is a truncated "
                            + "measurement, not an observation about this hop.";
                    return result;
                }

                result.ErrorType = ProbeResult.GlobalTimeoutErrorType;
                result.ErrorMessage =
                    "The probe had not completed when the global timeout elapsed. This is a "
                        + "truncated measurement, not an observation about this hop.";
                return result;
            }
        }
    }
}
