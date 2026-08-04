using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace RmmTraceroute.Core.Discovery
{
    /// <summary>Why resolution ended the way it did. Maps onto the CLI exit codes.</summary>
    public enum TargetResolutionStatus
    {
        /// <summary>An address was selected.</summary>
        Resolved,

        /// <summary>DNS lookup failed outright.</summary>
        DnsFailed,

        /// <summary>Lookup succeeded but returned no address of the requested family.</summary>
        NoUsableAddress,
    }

    /// <summary>The outcome of resolving a target, including the addresses not chosen.</summary>
    public sealed class TargetResolution
    {
        private TargetResolution(
            TargetResolutionStatus status,
            IPAddress selected,
            IEnumerable<IPAddress> candidates,
            bool wasLiteral,
            string message)
        {
            Status = status;
            SelectedAddress = selected;
            Candidates = candidates == null ? new List<IPAddress>() : candidates.ToList();
            WasIpLiteral = wasLiteral;
            Message = message;
        }

        public TargetResolutionStatus Status { get; private set; }

        /// <summary>The one address the whole run probes, or null on failure.</summary>
        public IPAddress SelectedAddress { get; private set; }

        /// <summary>
        /// Addresses resolution returned but the run did not probe. Recorded rather than
        /// discarded (spec criterion 5), because which address was chosen changes what was
        /// measured.
        /// </summary>
        public List<IPAddress> Candidates { get; private set; }

        /// <summary>True when the target was an IP literal, so no lookup was performed.</summary>
        public bool WasIpLiteral { get; private set; }

        /// <summary>Human-readable reason on failure, otherwise null.</summary>
        public string Message { get; private set; }

        public static TargetResolution Success(IPAddress selected, IEnumerable<IPAddress> others, bool wasLiteral)
        {
            return new TargetResolution(TargetResolutionStatus.Resolved, selected, others, wasLiteral, null);
        }

        public static TargetResolution Failure(TargetResolutionStatus status, string message)
        {
            return new TargetResolution(status, null, null, false, message);
        }
    }

    /// <summary>
    /// Turns a target string into exactly one address to probe.
    ///
    /// Resolution happens once per run and the selected address never changes mid-run
    /// (spec criterion 5). Re-resolving would silently change which path is being measured,
    /// which makes the measurement unattributable.
    /// </summary>
    public sealed class TargetResolver
    {
        private readonly IHostResolver _resolver;

        public TargetResolver(IHostResolver resolver)
        {
            if (resolver == null)
            {
                throw new System.ArgumentNullException("resolver");
            }

            _resolver = resolver;
        }

        public TargetResolution Resolve(string target)
        {
            if (string.IsNullOrEmpty(target))
            {
                return TargetResolution.Failure(TargetResolutionStatus.DnsFailed, "No target was supplied.");
            }

            IPAddress literal;
            if (IPAddress.TryParse(target, out literal))
            {
                if (literal.AddressFamily != AddressFamily.InterNetwork)
                {
                    return TargetResolution.Failure(
                        TargetResolutionStatus.NoUsableAddress,
                        "Only IPv4 targets are supported in this release: " + target);
                }

                return TargetResolution.Success(literal, new IPAddress[0], true);
            }

            IPAddress[] resolved;
            try
            {
                resolved = _resolver.Resolve(target);
            }
            catch (SocketException ex)
            {
                return TargetResolution.Failure(
                    TargetResolutionStatus.DnsFailed,
                    "DNS resolution failed for '" + target + "': " + ex.Message);
            }

            List<IPAddress> usable = (resolved ?? new IPAddress[0])
                .Where(a => a != null && a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();

            if (usable.Count == 0)
            {
                return TargetResolution.Failure(
                    TargetResolutionStatus.NoUsableAddress,
                    "No IPv4 address was returned for '" + target + "'.");
            }

            return TargetResolution.Success(usable[0], usable.Skip(1), false);
        }
    }
}
