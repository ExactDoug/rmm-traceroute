using System;
using System.IO;
using Xunit;

namespace RmmTraceroute.Cli.Tests
{
    /// <summary>
    /// Acceptance criterion 17 — no prompt, no wait on stdin, under any argument combination.
    ///
    /// An RMM component runs unattended as LocalSystem with no interactive desktop. A read from
    /// standard input would not prompt anyone; it would hang until the agent killed the process,
    /// and the operator would see a timed-out component rather than a diagnostic.
    /// </summary>
    public sealed class NeverBlocksOnInputTests
    {
        /// <summary>
        /// Fails the test instead of blocking it. A reader that blocked would hang the suite,
        /// which is a bad failure; throwing turns the same defect into a named assertion.
        /// </summary>
        private sealed class ExplodingReader : TextReader
        {
            public override int Read()
            {
                throw new InvalidOperationException("The process read from standard input.");
            }

            public override int Peek()
            {
                throw new InvalidOperationException("The process read from standard input.");
            }

            public override string ReadLine()
            {
                throw new InvalidOperationException("The process read from standard input.");
            }

            public override string ReadToEnd()
            {
                throw new InvalidOperationException("The process read from standard input.");
            }
        }

        /// <summary>
        /// Every argument shape that does not require the network: no arguments, help, version,
        /// an unknown option, an out-of-range value, a missing target, and a bad command.
        /// </summary>
        [Theory]
        [InlineData("")]
        [InlineData("help")]
        [InlineData("--help")]
        [InlineData("version")]
        [InlineData("--version")]
        [InlineData("trace")]
        [InlineData("trace example.com --nope")]
        [InlineData("trace example.com --max-hops 999")]
        [InlineData("trace example.com --json")]
        [InlineData("wat")]
        public void NoArgumentCombinationReadsStandardInput(string commandLine)
        {
            string[] args = commandLine.Length == 0
                ? new string[0]
                : commandLine.Split(' ');

            TextReader original = Console.In;
            try
            {
                Console.SetIn(new ExplodingReader());

                // Returns rather than blocking or throwing. The exit code itself is asserted by
                // ArgumentHandlingTests; what matters here is that it returned at all.
                Program.Run(args, new StringWriter(), new StringWriter());
            }
            finally
            {
                Console.SetIn(original);
            }
        }
    }
}
