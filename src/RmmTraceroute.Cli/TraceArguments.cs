using RmmTraceroute.Core.Discovery;

namespace RmmTraceroute.Cli
{
    /// <summary>A validated <c>trace</c> invocation.</summary>
    public sealed class TraceArguments
    {
        public TraceArguments()
        {
            Options = new RouteDiscoveryOptions();
        }

        /// <summary>The target exactly as typed.</summary>
        public string Target { get; set; }

        /// <summary>Discovery tunables, already range-checked.</summary>
        public RouteDiscoveryOptions Options { get; set; }

        /// <summary>
        /// True when stdout carries the JSON document and nothing else. Diagnostics move to
        /// stderr; no text report and no markers are printed (spec criteria 11 and 13).
        /// </summary>
        public bool Json { get; set; }

        /// <summary>
        /// Where to also write the JSON document, or null. Written atomically — temp file then
        /// rename — because an RMM agent may terminate the process mid-write and a half-written
        /// document at the expected path is worse than no document (spec criterion 14).
        /// </summary>
        public string OutputPath { get; set; }
    }

    /// <summary>
    /// The outcome of parsing a command line. A failure carries the exit code the process should
    /// use, so the exit-code contract lives in one place rather than being re-derived at each
    /// call site.
    /// </summary>
    public sealed class ParseResult
    {
        private ParseResult(TraceArguments arguments, int exitCode, string error, bool usageOnly)
        {
            Arguments = arguments;
            ExitCode = exitCode;
            Error = error;
            UsageOnly = usageOnly;
        }

        public TraceArguments Arguments { get; private set; }

        public int ExitCode { get; private set; }

        /// <summary>Message for stderr on failure, otherwise null.</summary>
        public string Error { get; private set; }

        /// <summary>True when the command was help or version — print and exit 0.</summary>
        public bool UsageOnly { get; private set; }

        public bool IsValid
        {
            get { return Error == null; }
        }

        public static ParseResult Valid(TraceArguments arguments)
        {
            return new ParseResult(arguments, ExitCodes.DestinationReached, null, false);
        }

        public static ParseResult Usage()
        {
            return new ParseResult(null, ExitCodes.DestinationReached, null, true);
        }

        /// <summary>
        /// Any argument problem is exit 10 — the execution-failure band. The diagnostic did not
        /// run, so it must not look like a diagnostic that ran (spec criteria 12, 15, 16).
        /// </summary>
        public static ParseResult Invalid(string error)
        {
            return new ParseResult(null, ExitCodes.InvalidArguments, error, false);
        }
    }
}
