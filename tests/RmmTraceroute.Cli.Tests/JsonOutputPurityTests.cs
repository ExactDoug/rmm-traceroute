using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RmmTraceroute.Cli.Tests.Fakes;
using RmmTraceroute.Core.Discovery;
using Xunit;

namespace RmmTraceroute.Cli.Tests
{
    /// <summary>
    /// Spec criterion 11: with <c>--json</c>, stdout carries the JSON document and nothing else.
    ///
    /// This is the criterion that makes the tool usable from automation at all. A consumer pipes
    /// stdout into a parser; one stray progress line and the whole run is unreadable, having
    /// otherwise succeeded.
    /// </summary>
    public sealed class JsonOutputPurityTests : IDisposable
    {
        private readonly string _directory;

        public JsonOutputPurityTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "rmmtr-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, true);
            }
            catch (IOException)
            {
            }
        }

        private static TraceArguments Arguments(bool json, string outputPath)
        {
            return new TraceArguments
            {
                Target = "example.com",
                Json = json,
                OutputPath = outputPath,
                Options = new RouteDiscoveryOptions
                {
                    MaxHops = 6,
                    PerProbeTimeoutMs = 200,
                    DispatchSpacingMs = 40,
                    ProbesPerTtl = 1,
                    PayloadBytes = 32,
                },
            };
        }

        [Fact]
        public async Task StdoutIsExactlyTheJsonDocument()
        {
            var command = new TraceCommand(new CountingProbe(3), new StubResolver("203.0.113.5"));
            var output = new StringWriter();
            var error = new StringWriter();

            int exitCode = await command.RunAsync(
                Arguments(true, null), output, error, CancellationToken.None);

            Assert.Equal(ExitCodes.DestinationReached, exitCode);

            // Parses whole, with nothing before or after it. Trailing newline only.
            string stdout = output.ToString();
            Assert.StartsWith("{", stdout.TrimStart(), StringComparison.Ordinal);
            Assert.EndsWith("}", stdout.TrimEnd(), StringComparison.Ordinal);

            JObject document = JObject.Parse(stdout);
            Assert.Equal("1.0", (string)document["schemaVersion"]);
            Assert.Equal(0, (int)document["exitCode"]);

            // None of the text report leaked into it.
            Assert.DoesNotContain("Tracing route to", stdout);
            Assert.DoesNotContain("Probe budget:", stdout.Substring(0, stdout.IndexOf('{') + 1));
        }

        [Fact]
        public async Task WithoutJsonTheTextReportIsUnchanged()
        {
            var command = new TraceCommand(new CountingProbe(3), new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            await command.RunAsync(
                Arguments(false, null), output, new StringWriter(), CancellationToken.None);

            Assert.Contains("Tracing route to", output.ToString());
            Assert.Contains("Destination reached at hop 3", output.ToString());
        }

        /// <summary>
        /// The diagnostic ran; the destination was simply not reached. Even then stdout must stay
        /// pure, because that is the case a component is most likely to be parsing.
        /// </summary>
        [Fact]
        public async Task StdoutStaysPureWhenTheDestinationIsNotReached()
        {
            var command = new TraceCommand(new CountingProbe(99), new StubResolver("203.0.113.5"));
            var output = new StringWriter();
            var error = new StringWriter();

            int exitCode = await command.RunAsync(
                Arguments(true, null), output, error, CancellationToken.None);

            Assert.Equal(ExitCodes.DestinationNotReached, exitCode);

            JObject document = JObject.Parse(output.ToString());
            Assert.False((bool)document["destination"]["destinationReached"]);
            Assert.Equal(1, (int)document["exitCode"]);
        }

        [Fact]
        public async Task DnsFailureWritesNothingAtAllToStdout()
        {
            var command = new TraceCommand(new CountingProbe(3), new FailingResolver());
            var output = new StringWriter();
            var error = new StringWriter();

            int exitCode = await command.RunAsync(
                Arguments(true, null), output, error, CancellationToken.None);

            Assert.Equal(ExitCodes.DnsFailed, exitCode);
            Assert.Equal(string.Empty, output.ToString());
            Assert.NotEqual(string.Empty, error.ToString());
        }

        /// <summary>Criterion 14 through the command: the file is the same document stdout got.</summary>
        [Fact]
        public async Task OutputWritesTheDocumentToTheRequestedPath()
        {
            string path = Path.Combine(_directory, "trace.json");
            var command = new TraceCommand(new CountingProbe(3), new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            int exitCode = await command.RunAsync(
                Arguments(true, path), output, new StringWriter(), CancellationToken.None);

            Assert.Equal(ExitCodes.DestinationReached, exitCode);
            Assert.True(File.Exists(path));
            Assert.Equal(output.ToString().Trim(), File.ReadAllText(path).Trim());
        }

        /// <summary>
        /// <c>--output</c> without <c>--json</c> still writes the document. The text report is for
        /// the console; the file is for whatever reads it afterwards.
        /// </summary>
        [Fact]
        public async Task OutputWorksWithoutJsonAndLeavesTheTextReportOnStdout()
        {
            string path = Path.Combine(_directory, "trace.json");
            var command = new TraceCommand(new CountingProbe(3), new StubResolver("203.0.113.5"));
            var output = new StringWriter();

            await command.RunAsync(
                Arguments(false, path), output, new StringWriter(), CancellationToken.None);

            Assert.Contains("Tracing route to", output.ToString());
            Assert.Equal("1.0", (string)JObject.Parse(File.ReadAllText(path))["schemaVersion"]);
        }

        /// <summary>
        /// A path that cannot be written is not a silent success. A component told to read the
        /// file would otherwise find nothing there and have no way to know why.
        /// </summary>
        [Fact]
        public async Task AnUnwritableOutputPathIsReportedRatherThanIgnored()
        {
            // A directory, not a file: the write cannot succeed.
            string path = Path.Combine(_directory, "adirectory");
            Directory.CreateDirectory(path);

            var command = new TraceCommand(new CountingProbe(3), new StubResolver("203.0.113.5"));
            var error = new StringWriter();

            int exitCode = await command.RunAsync(
                Arguments(true, path), new StringWriter(), error, CancellationToken.None);

            Assert.Equal(ExitCodes.InternalError, exitCode);
            Assert.Contains("Could not write --output file", error.ToString());
        }

        /// <summary>
        /// Codex finding on PR #3: the <c>exitCode</c> in the document must be the code the
        /// process actually returns.
        ///
        /// The document was serialized and written to stdout before the <c>--output</c> write was
        /// attempted, so an unwritable path produced a document claiming <c>exitCode</c> 0 from a
        /// process that exited 19. A consumer that parses stdout — the intended way to read this
        /// tool — would conclude the run succeeded. The field is worth nothing if it can disagree
        /// with the exit status it names.
        /// </summary>
        [Fact]
        public async Task TheReportedExitCodeMatchesTheProcessExitCodeWhenTheOutputFileFails()
        {
            string path = Path.Combine(_directory, "adirectory");
            Directory.CreateDirectory(path);

            var command = new TraceCommand(new CountingProbe(3), new StubResolver("203.0.113.5"));
            var output = new StringWriter();
            var error = new StringWriter();

            int exitCode = await command.RunAsync(
                Arguments(true, path), output, error, CancellationToken.None);

            Assert.Equal(ExitCodes.InternalError, exitCode);

            // Still a pure, parseable document on stdout — the diagnostic did run.
            JObject document = JObject.Parse(output.ToString());
            Assert.Equal(exitCode, (int)document["exitCode"]);
        }

        private sealed class FailingResolver : IHostResolver
        {
            public IPAddress[] Resolve(string host)
            {
                throw new System.Net.Sockets.SocketException(11001);
            }
        }
    }
}
