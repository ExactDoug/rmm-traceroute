using System;
using System.Globalization;

namespace RmmTraceroute.Cli
{
    /// <summary>
    /// A small internal parser — no third-party dependency, per the handoff section 28.5.
    ///
    /// Two rules it exists to enforce:
    /// <list type="bullet">
    ///   <item><description>
    ///     An unrecognized option is rejected and no diagnostic runs (spec criterion 15). A typo
    ///     in an RMM component variable must not silently become a default.
    ///   </description></item>
    ///   <item><description>
    ///     An out-of-range value is rejected, never coerced (spec criterion 16). Nothing here
    ///     clamps, so there is no clamp to report.
    ///   </description></item>
    /// </list>
    /// </summary>
    public static class ArgumentParser
    {
        private const int MaxHopsCeiling = 255;
        private const int TimeoutCeilingMs = 60000;
        private const int SpacingCeilingMs = 10000;
        private const int ProbesPerHopCeiling = 10;
        private const int PayloadCeilingBytes = 65500;
        private const int GlobalTimeoutCeilingSeconds = 3600;

        public static ParseResult Parse(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return ParseResult.Usage();
            }

            string command = args[0];
            switch (command)
            {
                case "help":
                case "--help":
                case "-h":
                case "version":
                case "--version":
                    return ParseResult.Usage();

                case "trace":
                    return ParseTrace(args);

                case "analyze":
                    return ParseResult.Invalid(
                        "'analyze' is not implemented yet. See doc/plan.md Phase 4.");

                default:
                    return ParseResult.Invalid("Unknown command: " + command);
            }
        }

        private static ParseResult ParseTrace(string[] args)
        {
            var parsed = new TraceArguments();

            for (int i = 1; i < args.Length; i++)
            {
                string token = args[i];

                if (!token.StartsWith("-", StringComparison.Ordinal))
                {
                    if (parsed.Target != null)
                    {
                        return ParseResult.Invalid(
                            "Only one target may be given; found a second: " + token);
                    }

                    parsed.Target = token;
                    continue;
                }

                switch (token)
                {
                    case "--ipv4":
                        // Accepted and already the only behaviour. IPv6 is Phase 8.
                        continue;

                    case "--json":
                        parsed.Json = true;
                        continue;

                    case "--output":
                        if (i + 1 >= args.Length)
                        {
                            return ParseResult.Invalid("--output requires a file path.");
                        }

                        i++;
                        if (parsed.OutputPath != null)
                        {
                            return ParseResult.Invalid("--output may only be given once.");
                        }

                        if (string.IsNullOrEmpty(args[i]) || args[i].StartsWith("-", StringComparison.Ordinal))
                        {
                            return ParseResult.Invalid("--output requires a file path, but got: " + args[i]);
                        }

                        parsed.OutputPath = args[i];
                        continue;
                }

                int value;
                ParseResult failure;
                if (!TryReadInt(args, ref i, token, out value, out failure))
                {
                    return failure;
                }

                switch (token)
                {
                    case "--max-hops":
                        if (!InRange(value, 1, MaxHopsCeiling))
                        {
                            return OutOfRange(token, value, 1, MaxHopsCeiling);
                        }

                        parsed.Options.MaxHops = value;
                        break;

                    case "--timeout-ms":
                        if (!InRange(value, 1, TimeoutCeilingMs))
                        {
                            return OutOfRange(token, value, 1, TimeoutCeilingMs);
                        }

                        parsed.Options.PerProbeTimeoutMs = value;
                        break;

                    case "--spacing-ms":
                        if (!InRange(value, 0, SpacingCeilingMs))
                        {
                            return OutOfRange(token, value, 0, SpacingCeilingMs);
                        }

                        parsed.Options.DispatchSpacingMs = value;
                        break;

                    case "--probes-per-hop":
                        if (!InRange(value, 1, ProbesPerHopCeiling))
                        {
                            return OutOfRange(token, value, 1, ProbesPerHopCeiling);
                        }

                        parsed.Options.ProbesPerTtl = value;
                        break;

                    case "--payload-bytes":
                        if (!InRange(value, 0, PayloadCeilingBytes))
                        {
                            return OutOfRange(token, value, 0, PayloadCeilingBytes);
                        }

                        parsed.Options.PayloadBytes = value;
                        break;

                    case "--global-timeout-seconds":
                        if (!InRange(value, 0, GlobalTimeoutCeilingSeconds))
                        {
                            return OutOfRange(token, value, 0, GlobalTimeoutCeilingSeconds);
                        }

                        parsed.Options.GlobalTimeoutSeconds = value;
                        break;

                    default:
                        return ParseResult.Invalid("Unknown option: " + token);
                }
            }

            if (string.IsNullOrEmpty(parsed.Target))
            {
                return ParseResult.Invalid("No target was given. Usage: rmm-traceroute trace <target>");
            }

            return ParseResult.Valid(parsed);
        }

        /// <summary>
        /// Reads the integer following an option. An unknown option is reported as unknown rather
        /// than as a missing value, so a typo produces the message that identifies it.
        /// </summary>
        private static bool TryReadInt(
            string[] args, ref int index, string token, out int value, out ParseResult failure)
        {
            value = 0;
            failure = null;

            if (!IsKnownValueOption(token))
            {
                failure = ParseResult.Invalid("Unknown option: " + token);
                return false;
            }

            if (index + 1 >= args.Length)
            {
                failure = ParseResult.Invalid(token + " requires a value.");
                return false;
            }

            index++;
            string raw = args[index];

            // Deliberately invariant: an RMM endpoint's locale must not change how a component
            // variable parses (spec criterion 10 in spirit).
            if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
            {
                failure = ParseResult.Invalid(token + " requires a whole number, but got: " + raw);
                return false;
            }

            return true;
        }

        private static bool IsKnownValueOption(string token)
        {
            switch (token)
            {
                case "--max-hops":
                case "--timeout-ms":
                case "--spacing-ms":
                case "--probes-per-hop":
                case "--payload-bytes":
                case "--global-timeout-seconds":
                    return true;
                default:
                    return false;
            }
        }

        private static bool InRange(int value, int low, int high)
        {
            return value >= low && value <= high;
        }

        private static ParseResult OutOfRange(string token, int value, int low, int high)
        {
            return ParseResult.Invalid(string.Format(
                CultureInfo.InvariantCulture,
                "{0} must be between {1} and {2}, but got {3}. The value was rejected, not adjusted.",
                token,
                low,
                high,
                value));
        }
    }
}
