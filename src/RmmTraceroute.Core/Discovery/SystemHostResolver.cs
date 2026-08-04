using System.Net;

namespace RmmTraceroute.Core.Discovery
{
    /// <summary>The real resolver. Never used by a unit test.</summary>
    public sealed class SystemHostResolver : IHostResolver
    {
        public IPAddress[] Resolve(string host)
        {
            return Dns.GetHostAddresses(host);
        }
    }
}
