using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using RmmTraceroute.Core.Discovery;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Acceptance criterion 5 — resolution happens once, the selected address does not change
    /// mid-run, and the addresses not chosen are recorded.
    /// </summary>
    public sealed class TargetResolverTests
    {
        private sealed class CountingResolver : IHostResolver
        {
            private readonly IPAddress[] _addresses;
            private readonly SocketException _failure;

            public CountingResolver(params string[] addresses)
            {
                _addresses = addresses.Select(IPAddress.Parse).ToArray();
            }

            public CountingResolver(SocketException failure)
            {
                _failure = failure;
                _addresses = new IPAddress[0];
            }

            public int Calls { get; private set; }

            public IPAddress[] Resolve(string host)
            {
                Calls++;
                if (_failure != null)
                {
                    throw _failure;
                }

                return _addresses;
            }
        }

        [Fact]
        public void AHostnameIsResolvedExactlyOnce()
        {
            var resolver = new CountingResolver("203.0.113.5", "203.0.113.6");

            TargetResolution resolution = new TargetResolver(resolver).Resolve("example.com");

            Assert.Equal(1, resolver.Calls);
            Assert.Equal(TargetResolutionStatus.Resolved, resolution.Status);
            Assert.Equal(IPAddress.Parse("203.0.113.5"), resolution.SelectedAddress);
        }

        [Fact]
        public void TheAddressesNotChosenAreRecorded()
        {
            var resolver = new CountingResolver("203.0.113.5", "203.0.113.6", "203.0.113.7");

            TargetResolution resolution = new TargetResolver(resolver).Resolve("example.com");

            List<IPAddress> candidates = resolution.Candidates;
            Assert.Equal(2, candidates.Count);
            Assert.Contains(candidates, a => a.Equals(IPAddress.Parse("203.0.113.6")));
            Assert.Contains(candidates, a => a.Equals(IPAddress.Parse("203.0.113.7")));
            Assert.DoesNotContain(candidates, a => a.Equals(resolution.SelectedAddress));
        }

        /// <summary>
        /// The selection is deterministic, which is what makes "does not change mid-run" hold:
        /// the run resolves once and probes one address, and asking again gives the same answer.
        /// </summary>
        [Fact]
        public void SelectionIsDeterministicAcrossRepeatedResolutions()
        {
            var resolver = new CountingResolver("203.0.113.5", "203.0.113.6");
            var target = new TargetResolver(resolver);

            Assert.Equal(target.Resolve("example.com").SelectedAddress, target.Resolve("example.com").SelectedAddress);
        }

        [Fact]
        public void AnIpLiteralIsUsedDirectlyWithoutADnsLookup()
        {
            var resolver = new CountingResolver("203.0.113.5");

            TargetResolution resolution = new TargetResolver(resolver).Resolve("198.51.100.9");

            Assert.Equal(0, resolver.Calls);
            Assert.True(resolution.WasIpLiteral);
            Assert.Equal(IPAddress.Parse("198.51.100.9"), resolution.SelectedAddress);
            Assert.Empty(resolution.Candidates);
        }

        /// <summary>Maps to exit 11 (spec criterion 12).</summary>
        [Fact]
        public void AFailedLookupIsReportedAsDnsFailure()
        {
            var resolver = new CountingResolver(new SocketException(11001));

            TargetResolution resolution = new TargetResolver(resolver).Resolve("no-such-host.invalid");

            Assert.Equal(TargetResolutionStatus.DnsFailed, resolution.Status);
            Assert.Null(resolution.SelectedAddress);
            Assert.Contains("no-such-host.invalid", resolution.Message);
        }

        /// <summary>Maps to exit 12 (spec criterion 12). IPv6 is out of scope for Milestone 1.</summary>
        [Fact]
        public void AnIpv6OnlyResultHasNoUsableAddress()
        {
            var resolver = new CountingResolver("2001:db8::1");

            TargetResolution resolution = new TargetResolver(resolver).Resolve("example.com");

            Assert.Equal(TargetResolutionStatus.NoUsableAddress, resolution.Status);
            Assert.Null(resolution.SelectedAddress);
        }

        [Fact]
        public void AnIpv6LiteralIsRejectedAsUnusable()
        {
            TargetResolution resolution = new TargetResolver(new CountingResolver()).Resolve("2001:db8::1");

            Assert.Equal(TargetResolutionStatus.NoUsableAddress, resolution.Status);
        }
    }
}
