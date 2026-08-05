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

        /// <summary>
        /// Codex finding on PR #3, round 4: a broken local ICMP stack is diagnosed as such even
        /// when a global timeout also fired.
        ///
        /// Both conditions are real at once on the host this tool is built for: ICMP blocked by
        /// policy makes every probe fail instantly, and instant failures mean dispatch is the only
        /// thing consuming the clock, so a short <c>--global-timeout-seconds</c> truncates the
        /// sweep as well. The timeout branch ran first and returned 13, whose message tells a
        /// technician the run needed longer — when nothing was ever going to answer and the
        /// actionable diagnostic, 14, names the firewall and the account privileges.
        ///
        /// Both codes are inside the could-not-run band, so this is a misdiagnosis rather than a
        /// contract breach. It is still the difference between a technician raising a timeout and
        /// a technician checking the thing that is actually wrong.
        /// </summary>
        [Fact]
        public async Task ABlockedIcmpStackIsReportedAsSuchEvenWhenTheGlobalTimeoutAlsoFired()
        {
            // Every probe fails locally and immediately, so no TTL ever produces an observation
            // and the 1s ceiling is spent entirely on the 100 ms dispatch stagger.
            TraceArguments arguments = Arguments(30, 100, 1);
            arguments.Options.GlobalTimeoutSeconds = 1;

            var command = new TraceCommand(
                new LocallyBrokenProbe(), new StubResolver("203.0.113.5"));
            var error = new StringWriter();

            int exitCode = await command.RunAsync(
                arguments, new StringWriter(), error, CancellationToken.None);

            Assert.Equal(ExitCodes.LocalIcmpFailure, exitCode);
            Assert.Contains("Local ICMP could not be executed", error.ToString());
        }

        /// <summary>
        /// A host whose ICMP stack refuses every send — blocked by host firewall, or an account
        /// without the privilege. The real probe turns this into a structured failure record
        /// rather than an exception (spec criterion 6), which is what it looks like here.
        /// </summary>
        private sealed class LocallyBrokenProbe : Core.Probing.IIcmpProbe
        {
            public Task<Core.Models.ProbeResult> SendAsync(
                System.Net.IPAddress destination,
                int ttl,
                int timeoutMs,
                byte[] payload,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(new Core.Models.ProbeResult
                {
                    Ttl = ttl,
                    Destination = destination,
                    Responder = null,
                    Status = System.Net.NetworkInformation.IPStatus.Unknown,
                    ErrorType = "SocketException",
                    ErrorMessage = "An attempt was made to access a socket in a way forbidden by "
                        + "its access permissions",
                });
            }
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
