using System.Net;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;

namespace RmmTraceroute.Core.Probing
{
    /// <summary>
    /// One TTL-limited ICMP echo probe. This is the seam the discovery algorithm is tested
    /// through: unit tests inject deterministic fakes here and never send live traffic
    /// (doc/spec.md, "Verification approach").
    ///
    /// Implementation contract:
    ///
    /// <list type="bullet">
    ///   <item><description>
    ///     Never faults. Every outcome — reply, timeout, or exception — comes back as a
    ///     <see cref="ProbeResult"/>, so a single failure cannot fault the batch
    ///     (spec criterion 6).
    ///   </description></item>
    ///   <item><description>
    ///     Never shares a <c>Ping</c> instance across overlapping sends. Probes run
    ///     concurrently, and a reused instance throws <c>InvalidOperationException</c>
    ///     (spec criterion 7).
    ///   </description></item>
    /// </list>
    ///
    /// The cancellation token is honoured cooperatively. .NET Framework 4.8 has no
    /// cancellation-token overload of <c>SendPingAsync</c> (spec criterion 19), so an
    /// implementation observes the token around the send with a <c>Task.WhenAny</c> deadline
    /// rather than passing it down.
    /// </summary>
    public interface IIcmpProbe
    {
        /// <summary>
        /// Sends one probe toward <paramref name="destination"/> with the given TTL.
        /// </summary>
        /// <param name="destination">The address to probe. Discovery aims every probe at the
        /// destination; intermediate routers are observed via Time Exceeded replies, never
        /// addressed directly.</param>
        /// <param name="ttl">The TTL to send with, 1 or greater.</param>
        /// <param name="timeoutMs">Per-probe timeout in milliseconds.</param>
        /// <param name="payload">Echo payload bytes.</param>
        /// <param name="cancellationToken">Observed cooperatively; see the remarks above.</param>
        /// <returns>A completed <see cref="ProbeResult"/>. The task does not fault.</returns>
        Task<ProbeResult> SendAsync(
            IPAddress destination,
            int ttl,
            int timeoutMs,
            byte[] payload,
            CancellationToken cancellationToken);
    }
}
