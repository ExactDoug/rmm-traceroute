using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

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

            if (result.TimedOutGlobally && !HasUsableHopData(result))
            {
                // A timeout that measured nothing is an execution failure; one that measured
                // something is exit 1, because partial results are a result (spec criterion 12).
                error.WriteLine(
                    "The global timeout elapsed before any hop produced a usable observation.");
                return ExitCodes.GlobalTimeout;
            }

            if (LocalIcmpUnavailable(result))
            {
                error.WriteLine(
                    "Local ICMP could not be executed. Check host firewall rules and the privileges "
                        + "of the account running this process.");
                return ExitCodes.LocalIcmpFailure;
            }

            TextReportWriter.Write(output, result, budget);

            return result.DestinationReached
                ? ExitCodes.DestinationReached
                : ExitCodes.DestinationNotReached;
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
                .Where(p => p.ErrorType != ProbeResult.GlobalTimeoutErrorType)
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
