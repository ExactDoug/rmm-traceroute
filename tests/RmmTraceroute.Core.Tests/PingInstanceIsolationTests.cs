using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Spec criterion 7: concurrent probes never share a <see cref="Ping"/> instance.
    ///
    /// <see cref="Ping"/> permits one outstanding send at a time and throws
    /// <c>InvalidOperationException</c> on a second — and route discovery overlaps every TTL by
    /// design, so sharing an instance is not a rare race but the normal path. The property that
    /// prevents it is instance isolation, so that is what is asserted here.
    ///
    /// Each probe is handed a <see cref="Ping"/> that has already been disposed. Its send fails
    /// immediately, which keeps the test packet-free (no unit test sends live traffic) while
    /// still driving the real <see cref="SystemPingProbe"/> lifecycle: acquire, send, fail,
    /// record, dispose.
    /// </summary>
    public class PingInstanceIsolationTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("203.0.113.9");

        [Fact]
        public async Task EveryConcurrentProbeGetsItsOwnPingInstance()
        {
            const int Concurrency = 25;

            var handedOut = new List<Ping>();
            var gate = new object();

            Func<Ping> factory = () =>
            {
                var ping = new Ping();
                ping.Dispose();
                lock (gate)
                {
                    handedOut.Add(ping);
                }

                return ping;
            };

            var probe = new SystemPingProbe(false, factory);
            var payload = new byte[32];

            var sends = new List<Task<ProbeResult>>(Concurrency);
            for (int ttl = 1; ttl <= Concurrency; ttl++)
            {
                sends.Add(probe.SendAsync(Destination, ttl, 200, payload, CancellationToken.None));
            }

            ProbeResult[] results = await Task.WhenAll(sends);

            // One instance per probe, and no instance handed to two probes. Reference identity is
            // the whole assertion: two probes holding the same reference is the failure.
            Assert.Equal(Concurrency, handedOut.Count);
            Assert.Equal(
                Concurrency,
                new HashSet<Ping>(handedOut, ReferenceEqualityComparer.Instance).Count);

            // The batch survived (spec criterion 6): every send failed, every failure is a record.
            Assert.Equal(Concurrency, results.Length);
            Assert.All(results, r => Assert.False(string.IsNullOrEmpty(r.ErrorType)));
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<Ping>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();

            public bool Equals(Ping x, Ping y)
            {
                return ReferenceEquals(x, y);
            }

            public int GetHashCode(Ping obj)
            {
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
            }
        }
    }
}
