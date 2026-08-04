using System;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

namespace RmmTraceroute.Cli.Tests.Fakes
{
    /// <summary>
    /// Counts probes so a test can assert that none were sent. No live traffic.
    /// </summary>
    public sealed class CountingProbe : IIcmpProbe
    {
        private readonly int _destinationTtl;
        private readonly object _gate = new object();

        /// <param name="destinationTtl">TTL at which the destination answers, or 0 for never.</param>
        public CountingProbe(int destinationTtl)
        {
            _destinationTtl = destinationTtl;
        }

        public int SendCount { get; private set; }

        public Task<ProbeResult> SendAsync(
            IPAddress destination,
            int ttl,
            int timeoutMs,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                SendCount++;
            }

            bool reached = _destinationTtl > 0 && ttl >= _destinationTtl;

            var result = new ProbeResult
            {
                Ttl = ttl,
                Destination = destination,
                Responder = reached
                    ? destination
                    : IPAddress.Parse("10.0.0." + ttl.ToString(CultureInfo.InvariantCulture)),
                Status = reached ? IPStatus.Success : IPStatus.TtlExpired,
                RoundTripTimeMs = ttl,
                SentUtc = DateTime.UtcNow,
                CompletedUtc = DateTime.UtcNow,
            };

            return Task.FromResult(result);
        }
    }

    /// <summary>A resolver that answers from a fixed list and never touches DNS.</summary>
    public sealed class StubResolver : IHostResolver
    {
        private readonly IPAddress[] _addresses;

        public StubResolver(params string[] addresses)
        {
            _addresses = Array.ConvertAll(addresses, IPAddress.Parse);
        }

        public IPAddress[] Resolve(string host)
        {
            return _addresses;
        }
    }
}
