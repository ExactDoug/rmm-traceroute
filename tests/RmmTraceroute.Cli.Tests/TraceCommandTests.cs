using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Cli.Tests.Fakes;
using RmmTraceroute.Core.Discovery;
using Xunit;

namespace RmmTraceroute.Cli.Tests
{
    /// <summary>
    /// Acceptance criteria 12 and 20 at the command level — the exit-code bands, and a probe
    /// budget that is enforced before anything is sent.
    /// </summary>
    public sealed class TraceCommandTests
    {
        private sealed class FailingResolver : IHostResolver
        {
            public System.Net.IPAddress[] Resolve(string host)
            {
                throw new SocketException(11001);
            }
        }

        private static TraceArguments Arguments(int maxHops, int spacingMs, int probesPerHop)
        {
            return new TraceArguments
            {
                Target = "example.com",
                Options = new RouteDiscoveryOptions
                {
                    MaxHops = maxHops,
                    PerProbeTimeoutMs = 200,
                    DispatchSpacingMs = spacingMs,
                    ProbesPerTtl = probesPerHop,
                    PayloadBytes = 32,
                },
            };
        }

        private static async Task<int> RunAsync(TraceCommand command, TraceArguments arguments, StringWriter output)
        {
            return await command.RunAsync(arguments, output, new StringWriter(), CancellationToken.None);
        }

        /// <summary>Criterion 12: reached is 0.</summary>
        [Fact]
        public async Task AReachedDestinationExitsZero()
        {
            var probe = new CountingProbe(3);
            var command = new TraceCommand(probe, new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            int exitCode = await RunAsync(command, Arguments(10, 40, 1), output);

            Assert.Equal(ExitCodes.DestinationReached, exitCode);
            Assert.Contains("Destination reached at hop 3", output.ToString());
        }

        /// <summary>
        /// Criterion 12, and the reason the bands exist: an unreachable destination is a finding,
        /// not a component failure, so it stays inside the ran-successfully band.
        /// </summary>
        [Fact]
        public async Task AnUnreachableDestinationExitsOneRatherThanTheFailureBand()
        {
            var probe = new CountingProbe(0);
            var command = new TraceCommand(probe, new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            int exitCode = await RunAsync(command, Arguments(5, 40, 1), output);

            Assert.Equal(ExitCodes.DestinationNotReached, exitCode);
            Assert.True(exitCode < 10, "An unreachable destination must not land in the >= 10 band.");
            Assert.Contains("Destination not reached", output.ToString());
        }

        /// <summary>Criterion 12: DNS failure is 11.</summary>
        [Fact]
        public async Task AFailedResolutionExitsEleven()
        {
            var command = new TraceCommand(new CountingProbe(1), new FailingResolver());

            int exitCode = await RunAsync(command, Arguments(5, 40, 1), new StringWriter());

            Assert.Equal(ExitCodes.DnsFailed, exitCode);
        }

        /// <summary>Criterion 12: no usable address for the family is 12.</summary>
        [Fact]
        public async Task AnIpv6OnlyTargetExitsTwelve()
        {
            var command = new TraceCommand(new CountingProbe(1), new StubResolver("2001:db8::1"));

            int exitCode = await RunAsync(command, Arguments(5, 40, 1), new StringWriter());

            Assert.Equal(ExitCodes.NoUsableAddress, exitCode);
        }

        /// <summary>
        /// Criterion 20, the part that matters: over budget means <b>zero probes are sent</b>.
        /// A check that runs after dispatch would satisfy the exit code and none of the purpose.
        /// </summary>
        [Fact]
        public async Task ARunOverTheTotalCeilingSendsNoProbesAndExitsTen()
        {
            var probe = new CountingProbe(3);
            var command = new TraceCommand(probe, new StubResolver("203.0.113.5"));
            var error = new StringWriter();

            // 255 hops x 5 probes = 1,275, above the 1,000 ceiling.
            int exitCode = await command.RunAsync(
                Arguments(255, 40, 5), new StringWriter(), error, CancellationToken.None);

            Assert.Equal(ExitCodes.InvalidArguments, exitCode);
            Assert.Equal(0, probe.SendCount);
            Assert.Contains("1275", error.ToString());
            Assert.Contains("No probes were sent", error.ToString());
        }

        /// <summary>Criterion 20's second ceiling: sustained rate.</summary>
        [Fact]
        public async Task ARunOverTheRateCeilingSendsNoProbesAndExitsTen()
        {
            var probe = new CountingProbe(3);
            var command = new TraceCommand(probe, new StubResolver("203.0.113.5"));
            var error = new StringWriter();

            // 25 ms spacing sustains 40 probes/sec, above the ceiling of 25.
            int exitCode = await command.RunAsync(
                Arguments(30, 25, 1), new StringWriter(), error, CancellationToken.None);

            Assert.Equal(ExitCodes.InvalidArguments, exitCode);
            Assert.Equal(0, probe.SendCount);
            Assert.Contains("Probe rate exceeded", error.ToString());
        }

        /// <summary>
        /// A compliant run reports how hard it probed, so a reader can weigh the result against
        /// the effort that produced it (spec criterion 20).
        /// </summary>
        [Fact]
        public async Task ACompliantRunReportsItsProbeBudget()
        {
            var command = new TraceCommand(new CountingProbe(2), new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            await RunAsync(command, Arguments(30, 50, 1), output);

            Assert.Contains("Probe budget: 30 of 1000 probes, 20 of 25 probes/sec.", output.ToString());
        }

        /// <summary>
        /// Criterion 5's reporting half: addresses resolution returned but the run did not probe
        /// are surfaced, because which one was chosen changes what was measured.
        /// </summary>
        [Fact]
        public async Task OtherResolvedAddressesAreReported()
        {
            var command = new TraceCommand(
                new CountingProbe(2), new StubResolver("203.0.113.5", "203.0.113.6"));
            var output = new StringWriter();

            await RunAsync(command, Arguments(5, 40, 1), output);

            Assert.Contains("Other resolved addresses not probed: 203.0.113.6", output.ToString());
        }

        /// <summary>
        /// Criterion 2 reaches the output, not just the model: a silent hop is labelled in a way
        /// a technician cannot read as packet loss.
        /// </summary>
        [Fact]
        public async Task ASilentHopIsLabelledAsNotEvidenceOfLoss()
        {
            var command = new TraceCommand(new SilentSecondHopProbe(), new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            await RunAsync(command, Arguments(4, 40, 1), output);

            string text = output.ToString();
            Assert.Contains("not evidence of loss", text);
            Assert.DoesNotContain("loss detected", text);
        }

        private sealed class SilentSecondHopProbe : Core.Probing.IIcmpProbe
        {
            public Task<Core.Models.ProbeResult> SendAsync(
                System.Net.IPAddress destination,
                int ttl,
                int timeoutMs,
                byte[] payload,
                CancellationToken cancellationToken)
            {
                bool silent = ttl == 2;
                return Task.FromResult(new Core.Models.ProbeResult
                {
                    Ttl = ttl,
                    Destination = destination,
                    Responder = silent ? null : System.Net.IPAddress.Parse("10.0.0." + ttl),
                    Status = silent
                        ? System.Net.NetworkInformation.IPStatus.TimedOut
                        : System.Net.NetworkInformation.IPStatus.TtlExpired,
                    RoundTripTimeMs = silent ? (long?)null : ttl,
                });
            }
        }
    }
}
