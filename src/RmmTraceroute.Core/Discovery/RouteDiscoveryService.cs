using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

namespace RmmTraceroute.Core.Discovery
{
    /// <summary>
    /// Discovers the route to an already-resolved destination by probing TTL 1..MaxHops.
    ///
    /// STAGE 2 STUB — this dispatches sequentially on purpose. It exists so the criterion 3 test
    /// has something real to fail against before the asynchronous sweep is written. Replaced in
    /// Stage 3. See doc/plan.md Phase 1.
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
            var probes = new List<ProbeResult>();

            // Sequential on purpose. Each silent TTL costs a full per-probe timeout, which is the
            // behaviour criterion 3 forbids and the behaviour tracert already has.
            for (int ttl = 1; ttl <= options.MaxHops; ttl++)
            {
                if (ttl > 1 && options.DispatchSpacingMs > 0)
                {
                    await Task.Delay(options.DispatchSpacingMs, cancellationToken).ConfigureAwait(false);
                }

                ProbeResult probe = await _probe
                    .SendAsync(destination, ttl, options.PerProbeTimeoutMs, payload, cancellationToken)
                    .ConfigureAwait(false);

                probes.Add(probe);
            }

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;

            foreach (ProbeResult probe in probes)
            {
                var hop = new HopDiscoveryResult { Ttl = probe.Ttl };
                hop.Probes.Add(probe);
                result.Hops.Add(hop);
            }

            return result;
        }
    }
}
