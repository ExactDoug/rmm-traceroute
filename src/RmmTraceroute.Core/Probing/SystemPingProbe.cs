using System;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;

namespace RmmTraceroute.Core.Probing
{
    /// <summary>
    /// The real probe, over <see cref="Ping"/>. Managed APIs only — output of
    /// <c>tracert</c>/<c>ping</c> is never parsed, because that is locale-brittle and invites
    /// command injection.
    ///
    /// Two lifecycle rules govern this type, and both come from acceptance criteria:
    ///
    /// <list type="bullet">
    ///   <item><description>
    ///     <b>A fresh <see cref="Ping"/> per probe, disposed once its send has settled.</b>
    ///     Overlapping sends on one instance throw <c>InvalidOperationException</c>
    ///     (spec criterion 7), and discovery deliberately overlaps every TTL.
    ///   </description></item>
    ///   <item><description>
    ///     <b>Nothing escapes as an exception.</b> Every failure becomes a structured record so
    ///     one bad probe cannot fault the batch (spec criterion 6).
    ///   </description></item>
    /// </list>
    /// </summary>
    public sealed class SystemPingProbe : IIcmpProbe
    {
        private readonly bool _dontFragment;
        private readonly Func<Ping> _pingFactory;

        public SystemPingProbe()
            : this(false)
        {
        }

        /// <param name="dontFragment">
        /// Defaults to false. PingTracer sets this true; that is deliberately not inherited
        /// pending lab testing (doc/decisions.md, open items).
        /// </param>
        public SystemPingProbe(bool dontFragment)
            : this(dontFragment, () => new Ping())
        {
        }

        /// <summary>
        /// Test seam. The factory exists so criterion 7 — concurrent probes never share a
        /// <see cref="Ping"/> instance — can be asserted rather than assumed from reading the
        /// <c>new Ping()</c> above, and asserted without sending a packet.
        /// </summary>
        internal SystemPingProbe(bool dontFragment, Func<Ping> pingFactory)
        {
            _dontFragment = dontFragment;
            _pingFactory = pingFactory;
        }

        public async Task<ProbeResult> SendAsync(
            IPAddress destination,
            int ttl,
            int timeoutMs,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            var result = new ProbeResult
            {
                Ttl = ttl,
                Sequence = 0,
                Destination = destination,
                Status = IPStatus.Unknown,
                SentUtc = DateTime.UtcNow,
            };

            var stopwatch = Stopwatch.StartNew();

            // A fresh instance per probe, never a shared or pooled one. Discovery deliberately
            // overlaps every TTL, and overlapping sends on one Ping throw
            // InvalidOperationException (spec criterion 7).
            Ping ping = _pingFactory();
            bool disposeHere = true;

            try
            {
                var options = new PingOptions(ttl, _dontFragment);
                Task<PingReply> send = ping.SendPingAsync(destination, timeoutMs, payload, options);

                // .NET Framework 4.8 has no cancellation-token overload of SendPingAsync
                // (spec criterion 19), so cancellation is a race against the send rather than a
                // token handed down.
                if (cancellationToken.CanBeCanceled)
                {
                    Task cancelled = WhenCancelled(cancellationToken);
                    if (!ReferenceEquals(await Task.WhenAny(send, cancelled).ConfigureAwait(false), send))
                    {
                        TryCancel(ping);

                        // The send is still in flight. Hand ownership to a continuation that
                        // observes its exception and disposes the instance afterwards, so
                        // nothing is left unobserved and nothing is disposed mid-send
                        // (spec criterion 8).
                        disposeHere = false;
                        DetachAndDispose(send, ping);

                        result.Status = IPStatus.Unknown;

                        // The shared constant, not the exception's type name. Nothing failed here:
                        // the run was told to stop. TraceCommand's local-ICMP check filters on
                        // exactly this value to tell "cut short" from "this host cannot ping", so
                        // an exception-shaped string would make a cancelled run look like a broken
                        // ICMP stack and report it to a technician as one.
                        result.ErrorType = ProbeResult.CancelledErrorType;
                        result.ErrorMessage = "The probe was cancelled before a reply arrived.";
                        return Complete(result, stopwatch);
                    }
                }

                PingReply reply = await send.ConfigureAwait(false);
                stopwatch.Stop();

                result.Status = reply.Status;
                result.Responder = ResponderOf(reply);
                result.RoundTripTimeMs = RoundTripOf(reply, stopwatch);
                return Complete(result, stopwatch);
            }
            catch (PingException ex)
            {
                return Failed(result, stopwatch, ex);
            }
            catch (SocketException ex)
            {
                return Failed(result, stopwatch, ex);
            }
            catch (ObjectDisposedException ex)
            {
                return Failed(result, stopwatch, ex);
            }
            catch (InvalidOperationException ex)
            {
                // Should be unreachable: one instance per probe is the whole point. Recorded
                // rather than thrown so the batch survives if it ever happens.
                return Failed(result, stopwatch, ex);
            }
            finally
            {
                if (disposeHere)
                {
                    ping.Dispose();
                }
            }
        }

        /// <summary>
        /// The address that answered. A timed-out reply reports <see cref="IPAddress.Any"/>
        /// rather than null, which would otherwise be recorded as a responder that does not exist.
        /// </summary>
        private static IPAddress ResponderOf(PingReply reply)
        {
            if (reply.Address == null)
            {
                return null;
            }

            if (reply.Status == IPStatus.TimedOut && IPAddress.Any.Equals(reply.Address))
            {
                return null;
            }

            return reply.Address;
        }

        /// <summary>
        /// Round-trip time, or null when there was no reply.
        ///
        /// Windows reports <c>RoundtripTime</c> as 0 for a Time Exceeded reply, so for anything
        /// other than a successful echo the locally measured elapsed time is used instead.
        /// Reporting a hop at 0 ms would be a fabricated measurement, and hop latency is read by
        /// technicians (doc/decisions.md).
        /// </summary>
        private static long? RoundTripOf(PingReply reply, Stopwatch stopwatch)
        {
            if (reply.Status == IPStatus.Success)
            {
                return reply.RoundtripTime;
            }

            if (reply.Status == IPStatus.TtlExpired || reply.Status == IPStatus.TimeExceeded)
            {
                return reply.RoundtripTime > 0 ? reply.RoundtripTime : (long)stopwatch.ElapsedMilliseconds;
            }

            return null;
        }

        private static ProbeResult Failed(ProbeResult result, Stopwatch stopwatch, Exception ex)
        {
            // The innermost exception carries the useful detail; PingException wraps a
            // SocketException on most local ICMP failures. The exception object itself is never
            // retained (spec criterion 6).
            Exception root = ex;
            while (root.InnerException != null)
            {
                root = root.InnerException;
            }

            result.Status = IPStatus.Unknown;
            result.Responder = null;
            result.RoundTripTimeMs = null;
            result.ErrorType = root.GetType().Name;
            result.ErrorMessage = root.Message;
            return Complete(result, stopwatch);
        }

        private static ProbeResult Complete(ProbeResult result, Stopwatch stopwatch)
        {
            stopwatch.Stop();
            result.CompletedUtc = DateTime.UtcNow;
            return result;
        }

        private static void TryCancel(Ping ping)
        {
            try
            {
                ping.SendAsyncCancel();
            }
            catch (Exception)
            {
                // Cancelling is best-effort; the continuation below cleans up either way.
            }
        }

        private static void DetachAndDispose(Task<PingReply> send, Ping ping)
        {
            send.ContinueWith(
                t =>
                {
                    // Touch the exception so the task is observed, then release the instance.
                    if (t.IsFaulted)
                    {
                        Exception ignored = t.Exception;
                        GC.KeepAlive(ignored);
                    }

                    ping.Dispose();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private static Task WhenCancelled(CancellationToken cancellationToken)
        {
            var completion = new TaskCompletionSource<bool>();
            cancellationToken.Register(() => completion.TrySetResult(true));
            return completion.Task;
        }
    }
}
