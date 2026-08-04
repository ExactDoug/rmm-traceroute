using System.Net;

namespace RmmTraceroute.Core.Discovery
{
    /// <summary>
    /// DNS lookup, behind a seam so tests can count resolutions without touching the network.
    /// </summary>
    public interface IHostResolver
    {
        /// <summary>
        /// Resolves a hostname to every address DNS returned.
        /// </summary>
        /// <exception cref="System.Net.Sockets.SocketException">Resolution failed.</exception>
        IPAddress[] Resolve(string host);
    }
}
