namespace RmmTraceroute.Cli
{
    /// <summary>
    /// Process exit codes.
    ///
    /// Two bands, and the boundary is the contract:
    ///   0-1  the diagnostic ran. 0 = destination reached, 1 = not reached or inconclusive.
    ///   10+  the diagnostic could not be performed.
    ///
    /// 2-9 are deliberately unused so the bands cannot blur as codes are added.
    ///
    /// Datto RMM reads a component's nonzero exit as "the component failed", not as "the
    /// monitored thing is unhealthy". An unreachable destination is a finding, so it must stay
    /// inside the ran-successfully band or every real network fault presents as a broken
    /// component. Concerning results are surfaced by RMMTR-WARN markers in output instead.
    ///
    /// The RMM wrapper's mapping rule is therefore a comparison, not a lookup table:
    ///   CLI &lt;= 1  -> RMM exit 0
    ///   CLI &gt;= 10 -> RMM nonzero
    ///
    /// These values are a public contract consumed by RMM automation. Changing one silently
    /// breaks every component branching on it. This file is a declared full-rigor path.
    /// </summary>
    public static class ExitCodes
    {
        // Band 1: the diagnostic ran.

        /// <summary>Ran; destination reached.</summary>
        public const int DestinationReached = 0;

        /// <summary>Ran; destination not reached, or the result was inconclusive.</summary>
        public const int DestinationNotReached = 1;

        // Band 2: the diagnostic could not be performed.

        /// <summary>Arguments were invalid, unknown, or out of range.</summary>
        public const int InvalidArguments = 10;

        /// <summary>DNS resolution failed for the requested target.</summary>
        public const int DnsFailed = 11;

        /// <summary>No usable destination address for the requested address family.</summary>
        public const int NoUsableAddress = 12;

        /// <summary>Global timeout elapsed without producing any usable partial result.</summary>
        public const int GlobalTimeout = 13;

        /// <summary>Local ICMP could not be executed: permissions or host firewall.</summary>
        public const int LocalIcmpFailure = 14;

        /// <summary>A required runtime prerequisite is missing.</summary>
        public const int PrerequisiteMissing = 15;

        /// <summary>Unexpected internal error.</summary>
        public const int InternalError = 19;
    }
}
