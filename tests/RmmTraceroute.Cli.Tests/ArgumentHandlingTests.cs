using Xunit;

namespace RmmTraceroute.Cli.Tests
{
    /// <summary>
    /// Acceptance criteria 15 and 16 — arguments are rejected, never coerced, and a rejected
    /// argument runs no diagnostic.
    /// </summary>
    public sealed class ArgumentHandlingTests
    {
        [Theory]
        [InlineData("--verbose")]
        [InlineData("--max-hop")]
        [InlineData("-x")]
        [InlineData("--resolve-hop-names")]
        public void AnUnknownOptionIsRejectedWithExitTen(string option)
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", option });

            Assert.False(result.IsValid);
            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("Unknown option", result.Error);
            Assert.Null(result.Arguments);
        }

        [Fact]
        public void AnUnknownCommandIsRejectedWithExitTen()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "traceroute", "example.com" });

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("Unknown command", result.Error);
        }

        /// <summary>Criterion 16 names both of these explicitly.</summary>
        [Theory]
        [InlineData("--timeout-ms", "-1")]
        [InlineData("--max-hops", "256")]
        [InlineData("--max-hops", "0")]
        [InlineData("--probes-per-hop", "0")]
        [InlineData("--spacing-ms", "-5")]
        [InlineData("--global-timeout-seconds", "-1")]
        public void AnOutOfRangeValueIsRejectedRatherThanCoerced(string option, string value)
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", option, value });

            Assert.False(result.IsValid);
            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("rejected, not adjusted", result.Error);

            // The point of the criterion: no clamped configuration survives the parse.
            Assert.Null(result.Arguments);
        }

        [Fact]
        public void AMaxHopsOf255IsAccepted()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", "--max-hops", "255" });

            Assert.True(result.IsValid);
            Assert.Equal(255, result.Arguments.Options.MaxHops);
        }

        [Fact]
        public void ANonNumericValueIsRejected()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", "--max-hops", "thirty" });

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("whole number", result.Error);
        }

        [Fact]
        public void AMissingValueIsRejected()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", "--max-hops" });

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("requires a value", result.Error);
        }

        [Fact]
        public void AMissingTargetIsRejected()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace" });

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("No target", result.Error);
        }

        [Fact]
        public void ASecondTargetIsRejectedRatherThanIgnored()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", "example.net" });

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("Only one target", result.Error);
        }

        /// <summary>
        /// Options the handoff lists but this milestone does not implement are rejected, not
        /// quietly accepted. Accepting a flag that does nothing is worse than refusing it: an RMM
        /// component would report success while measuring something else.
        ///
        /// <c>--json</c> was such an option in Phase 1 and is implemented now; <c>analyze</c>
        /// still is not, so the rule is asserted against what remains unbuilt.
        /// </summary>
        [Fact]
        public void AnUnimplementedCommandIsRejectedWithAPointerToItsPhase()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "analyze", "example.com" });

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("Phase 4", result.Error);
        }

        [Fact]
        public void JsonIsAccepted()
        {
            ParseResult result = ArgumentParser.Parse(new[] { "trace", "example.com", "--json" });

            Assert.True(result.IsValid);
            Assert.True(result.Arguments.Json);
            Assert.Null(result.Arguments.OutputPath);
        }

        [Fact]
        public void OutputTakesAPath()
        {
            ParseResult result = ArgumentParser.Parse(
                new[] { "trace", "example.com", "--json", "--output", @"C:\temp\trace.json" });

            Assert.True(result.IsValid);
            Assert.True(result.Arguments.Json);
            Assert.Equal(@"C:\temp\trace.json", result.Arguments.OutputPath);
        }

        /// <summary>
        /// A missing path must not swallow the next option. <c>--output --json</c> is a typo, and
        /// treating "--json" as a filename would write the document to a file called --json and
        /// report success (spec criterion 16, nothing is coerced).
        /// </summary>
        [Theory]
        [InlineData("trace example.com --output")]
        [InlineData("trace example.com --output --json")]
        public void OutputWithoutAPathIsRejected(string commandLine)
        {
            ParseResult result = ArgumentParser.Parse(commandLine.Split(' '));

            Assert.Equal(ExitCodes.InvalidArguments, result.ExitCode);
            Assert.Contains("--output requires a file path", result.Error);
        }

        [Theory]
        [InlineData("help")]
        [InlineData("--help")]
        [InlineData("version")]
        [InlineData("--version")]
        public void HelpAndVersionAreUsageOnly(string command)
        {
            ParseResult result = ArgumentParser.Parse(new[] { command });

            Assert.True(result.UsageOnly);
            Assert.Equal(ExitCodes.DestinationReached, result.ExitCode);
        }
    }
}
