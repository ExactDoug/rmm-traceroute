using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RmmTraceroute.Core.Discovery;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;
using RmmTraceroute.Core.Reporting;
using RmmTraceroute.Core.Tests.Fakes;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Spec criteria 9 and 10: the document is machine-valid, versioned, and unaffected by the
    /// locale of the endpoint that produced it.
    ///
    /// The locale case is not hypothetical for this product. The consumer is an RMM component
    /// running on whatever managed Windows machine it lands on, and a document emitting
    /// <c>1880,44</c> would be rejected by every JSON parser on the receiving end.
    /// </summary>
    public class JsonReportTests
    {
        private static readonly IPAddress Destination = IPAddress.Parse("203.0.113.9");

        [Fact]
        public async Task TheDocumentIsParseableVersionedAndPreservesRawStatuses()
        {
            JObject document = Parse(await SerializeARunAsync());

            Assert.Equal("1.0", (string)document["schemaVersion"]);
            Assert.False(string.IsNullOrEmpty((string)document["toolVersion"]));
            Assert.Equal("example.invalid", (string)document["requestedTarget"]);
            Assert.Equal(0, (int)document["exitCode"]);

            Assert.Equal("203.0.113.9", (string)document["destination"]["address"]);
            Assert.Equal("InterNetwork", (string)document["destination"]["addressFamily"]);
            Assert.True((bool)document["destination"]["destinationReached"]);
            Assert.Equal(3, (int)document["destination"]["destinationTtl"]);

            // ISO 8601, UTC, and round-trips back to a DateTime.
            string started = (string)document["startedUtc"];
            Assert.EndsWith("Z", started, StringComparison.Ordinal);
            Assert.True(DateTime.TryParse(
                started,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out DateTime _));

            // Numeric milliseconds, not a formatted string.
            Assert.Equal(JTokenType.Float, document["routeDiscovery"]["elapsedMs"].Type);

            JToken[] hops = document["routeDiscovery"]["hops"].ToArray();
            Assert.Equal(4, hops.Length);

            // The raw IPStatus survives both as its name and as its numeric value (criterion 9).
            JToken firstProbe = hops[0]["probes"][0];
            Assert.Equal("TtlExpired", (string)firstProbe["status"]);
            Assert.Equal((int)IPStatus.TtlExpired, (int)firstProbe["statusCode"]);
            Assert.Equal("10.0.0.1", (string)firstProbe["responder"]);

            // A silent hop is present and explicitly TimedOut — never absent, and never rendered
            // as loss (spec criterion 2).
            JToken silent = hops.Single(h => (int)h["ttl"] == 2);
            Assert.Empty(silent["responders"].ToArray());
            Assert.Equal("TimedOut", (string)silent["probes"][0]["status"]);

            // A reply from the destination above the reported TTL is marked, not counted.
            Assert.True((bool)hops.Single(h => (int)h["ttl"] == 4)["isPostDestinationResponse"]);

            Assert.Equal(4, (int)document["probeBudget"]["totalProbes"]);
            Assert.Equal(1000, (int)document["probeBudget"]["totalProbeCeiling"]);
        }

        /// <summary>
        /// Criterion 10. The serializer runs under a comma-decimal locale and the document must
        /// come out byte-identical to one produced under the invariant culture.
        /// </summary>
        [Fact]
        public async Task ACommaDecimalLocaleCannotAlterTheDocument()
        {
            // One run, serialized twice. Anything that differs is the culture's doing and nothing
            // else — the alternative, two runs, differs by its timestamps and proves nothing.
            Run run = await DiscoverAsync();

            string invariant = SerializeUnderCulture(run, CultureInfo.InvariantCulture);

            // de-DE writes 1880,44 for a double: the case criterion 10 exists for.
            var german = new CultureInfo("de-DE");
            Assert.Equal(",", german.NumberFormat.NumberDecimalSeparator);
            string emitted = SerializeUnderCulture(run, german);

            Assert.Equal(invariant, emitted);

            // And it is genuinely a decimal number, so the guarantee has something to bite on.
            double elapsed = (double)Parse(emitted)["routeDiscovery"]["elapsedMs"];
            Assert.Contains(".", Parse(emitted)["routeDiscovery"]["elapsedMs"].ToString());
            Assert.True(elapsed > 0);
        }

        private static string SerializeUnderCulture(Run run, CultureInfo culture)
        {
            CultureInfo previousCulture = Thread.CurrentThread.CurrentCulture;
            CultureInfo previousUiCulture = Thread.CurrentThread.CurrentUICulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = culture;
                Thread.CurrentThread.CurrentUICulture = culture;
                return JsonReportWriter.Serialize(run.Result, run.Budget, "0.1.0", 0);
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = previousCulture;
                Thread.CurrentThread.CurrentUICulture = previousUiCulture;
            }
        }

        /// <summary>
        /// Parses without Newtonsoft's date detection, which would turn an ISO timestamp back into
        /// a <see cref="DateTime"/> and re-render it on the way out — hiding the very formatting
        /// criterion 9 is about.
        /// </summary>
        private static JObject Parse(string json)
        {
            return JsonConvert.DeserializeObject<JObject>(
                json, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
        }

        /// <summary>
        /// A four-TTL run: a router, a silent hop, the destination, and a post-destination reply.
        /// Enough shape that the criteria above have something real to assert against.
        /// </summary>
        private static async Task<string> SerializeARunAsync()
        {
            Run run = await DiscoverAsync();
            return JsonReportWriter.Serialize(run.Result, run.Budget, "0.1.0", 0);
        }

        private sealed class Run
        {
            public RouteDiscoveryResult Result { get; set; }

            public ProbeBudget Budget { get; set; }
        }

        private static async Task<Run> DiscoverAsync()
        {
            var probe = new ScriptedIcmpProbe(ScriptedReply.TtlExpired(ttl => 1))
                .SilentAt(2)
                .At(3, ScriptedReply.Success(Destination, ttl => 2))
                .At(4, ScriptedReply.Success(Destination, ttl => 2));

            var options = new RouteDiscoveryOptions
            {
                MaxHops = 4,
                PerProbeTimeoutMs = 50,
                DispatchSpacingMs = 0,
                ProbesPerTtl = 1,
                GlobalTimeoutSeconds = 0,
            };

            RouteDiscoveryResult result = await new RouteDiscoveryService(probe)
                .DiscoverAsync("example.invalid", Destination, options, CancellationToken.None);

            return new Run { Result = result, Budget = ProbeBudget.Evaluate(4, 1, 0, 0, 50) };
        }
    }
}
