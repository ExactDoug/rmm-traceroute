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
                dispatched = await DispatchAsync(
                    destination, options, payload, stopwatch, budget, runCancellation.Token)
                    .ConfigureAwait(false);

                completed = await AwaitWithDeadlineAsync(dispatched, stopwatch, budget, runCancellation)
                    .ConfigureAwait(false);
            }

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;
            result.CompletedUtc = DateTime.UtcNow;

            if (!completed)
            {
                // Partial results are a result (spec criterion 12): a global timeout that still
                // produced usable hop data is not an execution failure.
                int outstanding = dispatched.Count(d => d.Task.Status != TaskStatus.RanToCompletion);
                result.TimedOutGlobally = true;
                result.Warnings.Add(string.Format(
                    CultureInfo.InvariantCulture,
                    "Global timeout of {0}s elapsed; {1} of {2} probes did not complete and the "
                        + "results are partial.",
                    options.GlobalTimeoutSeconds,
                    outstanding,
                    dispatched.Count));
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
        private async Task<List<DispatchedProbe>> DispatchAsync(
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
                    if (cancellationToken.IsCancellationRequested
                        || (budget.HasValue && stopwatch.Elapsed >= budget.Value))
                    {
                        return dispatched;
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
                        try
                        {
                            await Task.Delay(options.DispatchSpacingMs, cancellationToken)
                                .ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            // Stop dispatching, but still await what is already in flight below so
                            // no probe task is left unobserved.
                            return dispatched;
                        }
                    }
                }
            }

            return dispatched;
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

            public ProbeResult ToResult()
            {
                if (Task.Status == TaskStatus.RanToCompletion)
                {
                    return Task.Result;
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
