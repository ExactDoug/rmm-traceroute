using System;
using System.Collections.Generic;
using System.Diagnostics;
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
            var stopwatch = Stopwatch.StartNew();

            List<Task<ProbeResult>> dispatched = await DispatchAsync(
                destination, options, payload, cancellationToken).ConfigureAwait(false);

            bool completed = await AwaitWithDeadlineAsync(dispatched, options, cancellationToken)
                .ConfigureAwait(false);

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;

            if (!completed)
            {
                // Partial results are a result (spec criterion 12). Full global-timeout
                // lifecycle handling is Phase 2; what matters here is that the run ends.
                result.Warnings.Add("Global timeout elapsed; results are partial.");
            }

            Summarize(result, dispatched, destination);
            return result;
        }

        /// <summary>
        /// Starts every probe, staggered by the dispatch spacing, and returns their tasks without
        /// awaiting any reply. The stagger reduces burstiness and the chance of tripping ICMP
        /// policing (handoff section 20.3); it does not make the sweep sequential.
        /// </summary>
        private async Task<List<Task<ProbeResult>>> DispatchAsync(
            IPAddress destination,
            RouteDiscoveryOptions options,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            var dispatched = new List<Task<ProbeResult>>(options.MaxHops);

            int probesPerTtl = options.ProbesPerTtl < 1 ? 1 : options.ProbesPerTtl;
            int total = options.MaxHops * probesPerTtl;
            int sent = 0;

            for (int ttl = 1; ttl <= options.MaxHops; ttl++)
            {
                for (int sequence = 0; sequence < probesPerTtl; sequence++)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return dispatched;
                    }

                    dispatched.Add(_probe.SendAsync(
                        destination, ttl, options.PerProbeTimeoutMs, payload, cancellationToken));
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
        /// token passed down.
        /// </summary>
        private static async Task<bool> AwaitWithDeadlineAsync(
            List<Task<ProbeResult>> dispatched,
            RouteDiscoveryOptions options,
            CancellationToken cancellationToken)
        {
            Task all = Task.WhenAll(dispatched);

            if (options.GlobalTimeoutSeconds <= 0)
            {
                await all.ConfigureAwait(false);
                return true;
            }

            using (var deadlineCancellation = new CancellationTokenSource())
            {
                Task deadline = Task.Delay(
                    TimeSpan.FromSeconds(options.GlobalTimeoutSeconds), deadlineCancellation.Token);

                Task winner = await Task.WhenAny(all, deadline).ConfigureAwait(false);
                deadlineCancellation.Cancel();

                if (!ReferenceEquals(winner, all))
                {
                    return false;
                }

                await all.ConfigureAwait(false);
                return true;
            }
        }

        /// <summary>
        /// Turns completed probes into per-TTL hops and applies the lowest-TTL rule.
        /// </summary>
        private static void Summarize(
            RouteDiscoveryResult result,
            List<Task<ProbeResult>> dispatched,
            IPAddress destination)
        {
            // A probe still running when the deadline expired contributes nothing rather than
            // blocking. IIcmpProbe never faults, so a completed task always has a result.
            List<ProbeResult> probes = dispatched
                .Where(t => t.Status == TaskStatus.RanToCompletion)
                .Select(t => t.Result)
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
    }
}
