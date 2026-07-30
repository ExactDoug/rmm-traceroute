using System;

namespace RmmTraceroute.Cli
{
    /// <summary>
    /// Entry point. Nothing is implemented yet: this is the Phase 0 skeleton, present so the
    /// solution builds and the CI gate has something real to act on. Route discovery arrives in
    /// Phase 1, gated on the acceptance criteria in doc/spec.md.
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                WriteUsage();
                return ExitCodes.InvalidArguments;
            }

            switch (args[0])
            {
                case "version":
                case "--version":
                    Console.Out.WriteLine(ProductVersion);
                    return ExitCodes.DestinationReached;

                case "help":
                case "--help":
                case "-h":
                    WriteUsage();
                    return ExitCodes.DestinationReached;

                default:
                    Console.Error.WriteLine(
                        "rmm-traceroute: not implemented yet. See doc/plan.md Phase 1.");
                    return ExitCodes.InvalidArguments;
            }
        }

        /// <summary>
        /// Machine-readable version. The RMM wrapper compares this against the installed copy to
        /// decide whether to update, so the output is a bare version string and nothing else.
        /// </summary>
        private static string ProductVersion
        {
            get { return "0.1.0"; }
        }

        private static void WriteUsage()
        {
            Console.Out.WriteLine("rmm-traceroute " + ProductVersion);
            Console.Out.WriteLine();
            Console.Out.WriteLine("Usage: rmm-traceroute <command> <target> [options]");
            Console.Out.WriteLine();
            Console.Out.WriteLine("Commands:");
            Console.Out.WriteLine("  trace     Quick route discovery        (Phase 1, not implemented)");
            Console.Out.WriteLine("  analyze   Extended path analysis       (Phase 4, not implemented)");
            Console.Out.WriteLine("  version   Print the version and exit");
            Console.Out.WriteLine("  help      Print this message and exit");
        }
    }
}
