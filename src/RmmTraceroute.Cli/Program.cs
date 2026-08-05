using System;
using System.IO;
using System.Threading;

namespace RmmTraceroute.Cli
{
    /// <summary>
    /// Entry point. <c>trace</c> performs IPv4 route discovery with text or JSON output and the
    /// banded exit codes.
    ///
    /// Nothing here ever reads standard input, under any argument combination
    /// (spec criterion 17). An RMM component runs unattended as LocalSystem with no interactive
    /// desktop; a prompt would hang until the agent killed it.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            using (var cancellation = new CancellationTokenSource())
            {
                ConsoleCancelEventHandler onCancel = (sender, e) =>
                {
                    // Cancel the run rather than letting the runtime kill the process, so the
                    // partial results already measured can still be reported and any --output
                    // file is either complete or absent (handoff section 32.3, spec criterion 14).
                    // A second Ctrl+C is left to the runtime as the way out if cleanup stalls.
                    e.Cancel = !cancellation.IsCancellationRequested;
                    cancellation.Cancel();
                };

                Console.CancelKeyPress += onCancel;
                try
                {
                    return Run(args, Console.Out, Console.Error, cancellation.Token);
                }
                finally
                {
                    Console.CancelKeyPress -= onCancel;
                }
            }
        }

        /// <summary>
        /// The testable entry point: same behaviour as <see cref="Main"/>, with the console
        /// injected.
        /// </summary>
        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            return Run(args, output, error, CancellationToken.None);
        }

        /// <summary>
        /// As above, with the cancellation token <see cref="Main"/> wires to Ctrl+C.
        /// </summary>
        public static int Run(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
        {
            ParseResult parsed = ArgumentParser.Parse(args);

            if (parsed.UsageOnly)
            {
                if (IsVersionRequest(args))
                {
                    output.WriteLine(ProductVersion);
                }
                else
                {
                    WriteUsage(output);
                }

                return ExitCodes.DestinationReached;
            }

            if (!parsed.IsValid)
            {
                error.WriteLine(parsed.Error);
                WriteUsage(error);
                return parsed.ExitCode;
            }

            try
            {
                return TraceCommand.CreateDefault()
                    .RunAsync(parsed.Arguments, output, error, cancellationToken)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception ex)
            {
                error.WriteLine("Unexpected internal error: " + ex.GetType().Name + ": " + ex.Message);
                return ExitCodes.InternalError;
            }
        }

        private static bool IsVersionRequest(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return false;
            }

            return args[0] == "version" || args[0] == "--version";
        }

        /// <summary>
        /// Machine-readable version. The RMM wrapper compares this against the installed copy to
        /// decide whether to update, so the output is a bare version string and nothing else.
        /// </summary>
        private static string ProductVersion
        {
            get { return "0.1.0"; }
        }

        private static void WriteUsage(TextWriter writer)
        {
            writer.WriteLine("rmm-traceroute " + ProductVersion);
            writer.WriteLine();
            writer.WriteLine("Usage: rmm-traceroute <command> <target> [options]");
            writer.WriteLine();
            writer.WriteLine("Commands:");
            writer.WriteLine("  trace     Quick route discovery");
            writer.WriteLine("  analyze   Extended path analysis       (Phase 4, not implemented)");
            writer.WriteLine("  version   Print the version and exit");
            writer.WriteLine("  help      Print this message and exit");
            writer.WriteLine();
            writer.WriteLine("Trace options:");
            writer.WriteLine("  --max-hops <n>                Highest TTL to test        (default 30)");
            writer.WriteLine("  --timeout-ms <n>              Per-probe timeout          (default 1200)");
            writer.WriteLine("  --spacing-ms <n>              Delay between dispatches   (default 50)");
            writer.WriteLine("  --probes-per-hop <n>          Probes at each TTL         (default 1)");
            writer.WriteLine("  --payload-bytes <n>           Echo payload size          (default 32)");
            writer.WriteLine("  --global-timeout-seconds <n>  Overall ceiling, 0 = none  (default 0)");
            writer.WriteLine("  --ipv4                        IPv4 only (the only mode in this release)");
            writer.WriteLine("  --json                        Emit the JSON document on stdout only");
            writer.WriteLine("  --output <path>               Also write the JSON document to a file");
            writer.WriteLine();
            writer.WriteLine("Exit codes:");
            writer.WriteLine("  0   ran; destination reached");
            writer.WriteLine("  1   ran; destination not reached or inconclusive");
            writer.WriteLine("  10+ could not run (see doc/spec.md criterion 12)");
        }
    }
}
