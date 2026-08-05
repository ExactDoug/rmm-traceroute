using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

namespace RmmTraceroute.Core.Reporting
{
    /// <summary>
    /// The machine-readable report. Shape follows doc/ref/development-handoff.md section 30.2,
    /// reduced to what Milestone 1 measures — the analysis sections exist as empty placeholders so
    /// a consumer written now does not have to change shape when Phases 3 to 6 fill them in.
    ///
    /// The document is projected explicitly rather than serialized off the domain model. JSON is a
    /// public contract consumed by RMM automation, and a rename of a private field should not be
    /// able to break it silently.
    ///
    /// Three criteria govern this type:
    /// <list type="bullet">
    ///   <item><description>
    ///     <b>Criterion 9</b> — parseable, versioned, ISO 8601 UTC timestamps, numeric
    ///     milliseconds, raw <c>IPStatus</c> values preserved.
    ///   </description></item>
    ///   <item><description>
    ///     <b>Criterion 10</b> — the host locale cannot alter it. Everything is written under
    ///     the invariant culture, so a comma-decimal endpoint still emits <c>1880.44</c>.
    ///   </description></item>
    ///   <item><description>
    ///     <b>Criterion 11</b> — the caller writes this to stdout and nothing else. Logs and
    ///     warnings belong on stderr.
    ///   </description></item>
    /// </list>
    /// </summary>
    public static class JsonReportWriter
    {
        /// <summary>
        /// Version of the output contract, not of the tool. Consumers branch on this; bump it when
        /// the shape changes in a way that could break a reader.
        /// </summary>
        public const string SchemaVersion = "1.0";

        private static readonly JsonSerializerSettings Settings = CreateSettings();

        public static string Serialize(
            RouteDiscoveryResult result,
            ProbeBudget budget,
            string toolVersion,
            int exitCode)
        {
            if (result == null)
            {
                throw new ArgumentNullException("result");
            }

            object document = BuildDocument(result, budget, toolVersion, exitCode);
            return JsonConvert.SerializeObject(document, Settings);
        }

        private static JsonSerializerSettings CreateSettings()
        {
            return new JsonSerializerSettings
            {
                Formatting = Formatting.Indented,

                // Criterion 10. Newtonsoft writes JSON numbers invariantly regardless, but stating
                // it here means the guarantee does not rest on a library default that could change.
                Culture = CultureInfo.InvariantCulture,

                // Criterion 9: ISO 8601, always UTC, never the host's local offset.
                DateFormatHandling = DateFormatHandling.IsoDateFormat,
                DateTimeZoneHandling = DateTimeZoneHandling.Utc,
                DateFormatString = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",

                // camelCase is not applied by convention: every name below is written literally, so
                // the contract is readable in this file rather than inferred from a naming policy.
                ContractResolver = new DefaultContractResolver(),
            };
        }

        private static object BuildDocument(
            RouteDiscoveryResult result, ProbeBudget budget, string toolVersion, int exitCode)
        {
            return new Dictionary<string, object>
            {
                { "schemaVersion", SchemaVersion },
                { "toolVersion", toolVersion },
                { "mode", "discovery" },
                { "startedUtc", result.StartedUtc },
                { "completedUtc", result.CompletedUtc },
                { "requestedTarget", result.RequestedTarget },
                { "destination", BuildDestination(result) },
                { "probeBudget", BuildBudget(budget) },
                { "routeDiscovery", BuildRouteDiscovery(result) },

                // Placeholders for the phases that will fill them. Present and empty is a more
                // stable contract than absent, because a consumer can iterate either way.
                { "hopAnalysis", new object[0] },
                { "destinationAnalysis", null },
                { "tcpAnalysis", null },
                { "findings", new object[0] },

                { "warnings", result.Warnings.ToArray() },
                { "exitCode", exitCode },
            };
        }

        private static object BuildDestination(RouteDiscoveryResult result)
        {
            return new Dictionary<string, object>
            {
                { "address", Format(result.DestinationAddress) },
                { "addressFamily", result.AddressFamily.ToString() },
                { "destinationReached", result.DestinationReached },
                { "destinationTtl", result.DestinationTtl },
                {
                    "otherResolvedAddresses",
                    result.ResolvedCandidates.Select(Format).ToArray()
                },
            };
        }

        private static object BuildBudget(ProbeBudget budget)
        {
            if (budget == null)
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                { "totalProbes", budget.TotalProbes },
                { "totalProbeCeiling", ProbeBudget.MaximumTotalProbes },

                // Infinity has no JSON representation; an unbounded burst is reported as null
                // rather than as a token no parser accepts.
                {
                    "probesPerSecond",
                    double.IsInfinity(budget.ProbesPerSecond) ? (double?)null : budget.ProbesPerSecond
                },
                { "probesPerSecondCeiling", ProbeBudget.MaximumProbesPerSecond },
            };
        }

        private static object BuildRouteDiscovery(RouteDiscoveryResult result)
        {
            return new Dictionary<string, object>
            {
                { "maximumTtlTested", result.MaximumTtlTested },
                { "elapsedMs", Round(result.Elapsed.TotalMilliseconds) },
                { "timedOutGlobally", result.TimedOutGlobally },
                { "cancelled", result.Cancelled },
                { "hops", result.Hops.Select(BuildHop).ToArray() },
            };
        }

        private static object BuildHop(HopDiscoveryResult hop)
        {
            return new Dictionary<string, object>
            {
                { "ttl", hop.Ttl },
                { "responders", hop.Responders.Select(Format).ToArray() },
                { "destinationReached", hop.DestinationReached },
                { "isPostDestinationResponse", hop.IsPostDestinationResponse },
                { "probes", hop.Probes.Select(BuildProbe).ToArray() },
            };
        }

        private static object BuildProbe(ProbeResult probe)
        {
            return new Dictionary<string, object>
            {
                { "sequence", probe.Sequence },
                { "responder", Format(probe.Responder) },

                // The raw IPStatus, both ways (criterion 9). The name is what a technician reads;
                // the numeric value is what survives if a future framework adds a status this
                // build has never heard of.
                { "status", probe.Status.ToString() },
                { "statusCode", (int)probe.Status },

                { "roundTripTimeMs", probe.RoundTripTimeMs },
                { "sentUtc", probe.SentUtc },
                { "completedUtc", probe.CompletedUtc },
                { "errorType", probe.ErrorType },
                { "errorMessage", probe.ErrorMessage },
            };
        }

        /// <summary>
        /// Milliseconds to two decimal places. Deliberately fractional: a whole-number-only
        /// document would make criterion 10's decimal-separator guarantee untestable.
        /// </summary>
        private static double Round(double milliseconds)
        {
            return Math.Round(milliseconds, 2, MidpointRounding.AwayFromZero);
        }

        private static string Format(IPAddress address)
        {
            return address == null ? null : address.ToString();
        }
    }
}
