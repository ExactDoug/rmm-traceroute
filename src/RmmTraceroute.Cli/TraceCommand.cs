using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;
using RmmTraceroute.Core.Reporting;

namespace RmmTraceroute.Cli
{
    /// <summary>
    /// Runs one <c>trace</c>: resolve, check the probe budget, sweep, report.
    ///
    /// Writers are injected rather than taken from <see cref="Console"/> so the output and
    /// exit-code contracts can be asserted by a test instead of by reading the code.
    /// </summary>
    public sealed class TraceCommand
    {
        private readonly IIcmpProbe _probe;
        private readonly IHostResolver _resolver;

        public TraceCommand(IIcmpProbe probe, IHostResolver resolver)
        {
            _probe = probe;
            _resolver = resolver;
        }

        public static TraceCommand CreateDefault()
        {
            return new TraceCommand(new SystemPingProbe(), new SystemHostResolver());
        }

        public async Task<int> RunAsync(
            TraceArguments arguments, TextWriter output, TextWriter error, CancellationToken cancellationToken)
        {
            TargetResolution resolution = new TargetResolver(_resolver).Resolve(arguments.Target);
            if (resolution.Status == TargetResolutionStatus.DnsFailed)
            {
                error.WriteLine(resolution.Message);
                return ExitCodes.DnsFailed;
            }

            if (resolution.Status == TargetResolutionStatus.NoUsableAddress)
            {
                error.WriteLine(resolution.Message);
                return ExitCodes.NoUsableAddress;
            }

            // Pre-flight, before a single probe exists (spec criterion 20).
            ProbeBudget budget = ProbeBudget.Evaluate(
                arguments.Options.MaxHops,
                arguments.Options.ProbesPerTtl,
                0,
                0,
                arguments.Options.DispatchSpacingMs);

            if (!budget.IsWithinBudget)
            {
                error.WriteLine(budget.BreachMessage);
                return ExitCodes.InvalidArguments;
            }

            RouteDiscoveryResult result;
            try
            {
                result = await new RouteDiscoveryService(_probe)
                    .DiscoverAsync(arguments.Target, resolution.SelectedAddress, arguments.Options, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error.WriteLine("Unexpected internal error: " + ex.GetType().Name + ": " + ex.Message);
                return ExitCodes.InternalError;
            }

            result.ResolvedCandidates.AddRange(resolution.Candidates);

            // Checked before the timeout branch, because both conditions are real at once on the
            // host this tool is built for: ICMP blocked by policy makes every probe fail
            // instantly, and instant failures mean dispatch is the only thing consuming the clock,
            // so a short --global-timeout-seconds truncates the sweep too. Reporting the timeout
            // first tells a technician the run needed longer, when nothing was ever going to
            // answer. This check only fires when a probe actually reached the local ICMP stack and
            // every such probe failed there, so a run the deadline genuinely cut short — which has
            // no such probes to judge — still falls through to the timeout below.
            if (LocalIcmpUnavailable(result))
            {
                error.WriteLine(
                    "Local ICMP could not be executed. Check host firewall rules and the privileges "
                        + "of the account running this process.");
                return ExitCodes.LocalIcmpFailure;
            }

            if ((result.TimedOutGlobally || result.Cancelled) && !HasUsableHopData(result))
            {
                // A run cut short having measured nothing is an execution failure; one that
                // measured something is exit 1, because partial results are a result
                // (spec criterion 12). Cancellation shares code 13 rather than inventing one:
                // the two bands are ratified, 2-9 is deliberately empty, and the condition
                // 13 names — cut short with no usable partial result — is exactly this.
                error.WriteLine(result.Cancelled
                    ? "The run was cancelled before any hop produced a usable observation."
                    : "The global timeout elapsed before any hop produced a usable observation.");
                return ExitCodes.GlobalTimeout;
            }

            int exitCode = result.DestinationReached
                ? ExitCodes.DestinationReached
                : ExitCodes.DestinationNotReached;

            // The file is written before stdout, because writing it can change the exit code and
            // the document carries that code. Emitting stdout first produced a document claiming
            // exitCode 0 from a process that went on to exit 19 — and stdout is the intended way
            // to read this tool, so a consumer parsing it would conclude the run had succeeded.
            // The field is worth nothing if it can disagree with the status it names.
            if (arguments.OutputPath != null)
            {
                string fileJson = JsonReportWriter.Serialize(result, budget, ToolVersion, exitCode);
                if (!TryWriteOutputFile(arguments.OutputPath, fileJson, error))
                {
                    // The diagnostic ran, but the caller asked for a file and did not get one.
                    // Silently exiting 0 would let a component believe a document exists at that
                    // path. No file survives this branch, so the code it would have carried
                    // cannot be read anywhere.
                    exitCode = ExitCodes.InternalError;
                }
            }

            if (arguments.Json)
            {
                // Criterion 11: stdout is the document and nothing else. Every diagnostic in this
                // method already writes to stderr, and the warnings are repeated there so a
                // technician watching the console still sees them.
                output.WriteLine(JsonReportWriter.Serialize(result, budget, ToolVersion, exitCode));

                foreach (string warning in result.Warnings)
                {
                    error.WriteLine(warning);
                }
            }
            else
            {
                TextReportWriter.Write(output, result, budget);
            }

            return exitCode;
        }

        /// <summary>
        /// The assembly version, reported as <c>toolVersion</c> so a consumer can tell which build
        /// produced a document.
        /// </summary>
        private static string ToolVersion
        {
            get
            {
                Version version = typeof(TraceCommand).Assembly.GetName().Version;
                return version == null ? "0.0.0" : version.ToString();
            }
        }

        private static bool TryWriteOutputFile(string path, string json, TextWriter error)
        {
            try
            {
                AtomicFileWriter.Write(path, json);
                return true;
            }
            catch (IOException ex)
            {
                error.WriteLine("Could not write --output file '" + path + "': " + ex.Message);
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                error.WriteLine("Could not write --output file '" + path + "': " + ex.Message);
                return false;
            }
            catch (ArgumentException ex)
            {
                error.WriteLine("Could not write --output file '" + path + "': " + ex.Message);
                return false;
            }
            catch (NotSupportedException ex)
            {
                error.WriteLine("Could not write --output file '" + path + "': " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// True when no probe produced any ICMP outcome at all and every one failed locally.
        /// That is a broken host, not a finding about the network, so it belongs in the
        /// execution-failure band (spec criterion 12, exit 14).
        /// </summary>
        private static bool LocalIcmpUnavailable(RouteDiscoveryResult result)
        {
            // A probe cut short by the global deadline never reached the local ICMP stack, so it
            // is no evidence either way about whether that stack works.
            ProbeResult[] probes = result.Hops
                .SelectMany(h => h.Probes)
                .Where(p => p.ErrorType != ProbeResult.GlobalTimeoutErrorType
                    && p.ErrorType != ProbeResult.CancelledErrorType)
                .ToArray();

            return probes.Length > 0 && probes.All(p => p.ErrorType != null);
        }

        /// <summary>
        /// True when at least one probe produced a real ICMP outcome — a reply, or a timeout that
        /// the probe itself observed. Probes cut short by the global deadline measured nothing.
        /// </summary>
        private static bool HasUsableHopData(RouteDiscoveryResult result)
        {
            return result.Hops
                .SelectMany(h => h.Probes)
                .Any(p => p.ErrorType == null);
        }
    }

    /// <summary>
    /// Technician-readable output. Consumers are RMM components and technicians, so the shape is
    /// stable and unlocalized: invariant culture, ASCII, one hop per line.
    /// </summary>
    public static class TextReportWriter
    {
        public static void Write(TextWriter output, RouteDiscoveryResult result, ProbeBudget budget)
        {
            output.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "Tracing route to {0} [{1}], {2} hops max",
                result.RequestedTarget,
                result.DestinationAddress,
                result.MaximumTtlTested));
            output.WriteLine();

            foreach (HopDiscoveryResult hop in result.Hops)
            {
                output.WriteLine(FormatHop(hop));
            }

            output.WriteLine();

            if (result.DestinationReached)
            {
                output.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "Destination reached at hop {0} in {1:F0} ms.",
                    result.DestinationTtl,
                    result.Elapsed.TotalMilliseconds));
            }
            else
            {
                output.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "Destination not reached within {0} hops ({1:F0} ms elapsed).",
                    result.MaximumTtlTested,
                    result.Elapsed.TotalMilliseconds));
            }

            if (result.ResolvedCandidates.Count > 0)
            {
                output.WriteLine("Other resolved addresses not probed: "
                    + string.Join(", ", result.ResolvedCandidates.Select(a => a.ToString()).ToArray()));
            }

            output.WriteLine(budget.Describe());

            foreach (string warning in result.Warnings)
            {
                output.WriteLine(warning);
            }
        }

        private static string FormatHop(HopDiscoveryResult hop)
        {
            string responders = hop.Responders.Count == 0
                ? "*"
                : string.Join(", ", hop.Responders.Select(a => a.ToString()).ToArray());

            string rtt = FormatRtt(hop);

            string line = string.Format(
                CultureInfo.InvariantCulture,
                "{0,3}  {1,8}  {2}",
                hop.Ttl,
                rtt,
                responders);

            if (hop.IsPostDestinationResponse)
            {
                // Named rather than hidden: a reply from the destination above the reported hop
                // count was already in flight, and is not a further hop (spec criterion 1).
                line += "  (post-destination reply)";
            }
            else if (hop.Responders.Count == 0)
            {
                // A hop that generates no ICMP error is not evidence of forwarding loss, and the
                // output must not let anyone read it that way (spec criterion 2).
                line += "  (no reply; not evidence of loss)";
            }

            return line;
        }

        private static string FormatRtt(HopDiscoveryResult hop)
        {
            long[] times = hop.Probes
                .Where(p => p.RoundTripTimeMs.HasValue)
                .Select(p => p.RoundTripTimeMs.Value)
                .ToArray();

            if (times.Length == 0)
            {
                return "*";
            }

            return times.Min().ToString(CultureInfo.InvariantCulture) + " ms";
        }
    }
}
