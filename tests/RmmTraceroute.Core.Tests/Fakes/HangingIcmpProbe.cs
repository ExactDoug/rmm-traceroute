using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using RmmTraceroute.Core.Models;
using RmmTraceroute.Core.Probing;

namespace RmmTraceroute.Core.Tests.Fakes
{
    /// <summary>
    /// Scenario G's probe: some TTLs answer normally, others return a task that never completes.
    /// The hanging probes model a <c>SendPingAsync</c> that outlives the global deadline —
    /// .NET Framework 4.8 has no way to cancel one (spec criterion 19), so the run must end
    /// without them.
    ///
    /// The point of the fake is what happens <em>after</em> the deadline. A real send that is
    /// abandoned mid-flight can still fault later, and if nothing observed it the exception
    /// surfaces from the finalizer thread. <see cref="FaultAndReleasePending"/> reproduces
    /// exactly that: it faults every still-pending probe with a uniquely marked exception and
    /// drops the fake's own reference, so the tasks become collectable and the unobserved-
    /// exception path can be asserted rather than assumed (spec criterion 8).
    /// </summary>
    public sealed class HangingIcmpProbe : IIcmpProbe
    {
        private readonly HashSet<int> _hangingTtls;
        private readonly string _faultMarker;
        private readonly List<TaskCompletionSource<ProbeResult>> _pending =
            new List<TaskCompletionSource<ProbeResult>>();
        private readonly List<CancellationToken> _tokens = new List<CancellationToken>();
        private readonly object _gate = new object();

        /// <param name="faultMarker">
        /// A string embedded in every fault raised by this fake. The unobserved-exception handler
        /// is process-wide, so the marker is what keeps this assertion from seeing another test's
        /// exceptions or leaking into one.
        /// </param>
        /// <param name="hangingTtls">TTLs whose probe never completes on its own.</param>
        public HangingIcmpProbe(string faultMarker, params int[] hangingTtls)
        {
            _faultMarker = faultMarker;
            _hangingTtls = new HashSet<int>(hangingTtls ?? new int[0]);
        }

        /// <summary>
        /// When true, a hanging probe honours the cancellation token by completing with a
        /// <see cref="ProbeResult.CancelledErrorType"/> record — which is exactly what the real
        /// <c>SystemPingProbe</c> does when the service cancels it at the deadline.
        ///
        /// This is the path scenario G does not reach: its probes hang forever and are still
        /// incomplete when <c>Summarize</c> runs, so a service that decided "outstanding" by
        /// re-reading task state afterwards would look correct. A probe that settles inside the
        /// cleanup grace exposes the difference.
        /// </summary>
        public bool CompletesOnCancellation { get; set; }

        public Task<ProbeResult> SendAsync(
            IPAddress destination,
            int ttl,
            int timeoutMs,
            byte[] payload,
            CancellationToken cancellationToken)
        {
            if (_hangingTtls.Contains(ttl))
            {
                var pending = new TaskCompletionSource<ProbeResult>();
                lock (_gate)
                {
                    _pending.Add(pending);
                    _tokens.Add(cancellationToken);
                }

                if (CompletesOnCancellation)
                {
                    int cancelledTtl = ttl;
                    IPAddress cancelledDestination = destination;
                    cancellationToken.Register(() => pending.TrySetResult(new ProbeResult
                    {
                        Ttl = cancelledTtl,
                        Sequence = 0,
                        Destination = cancelledDestination,
                        Responder = null,
                        Status = IPStatus.Unknown,
                        RoundTripTimeMs = null,
                        SentUtc = DateTime.UtcNow,
                        CompletedUtc = DateTime.UtcNow,
                        ErrorType = ProbeResult.CancelledErrorType,
                        ErrorMessage = "The probe was cancelled before a reply arrived.",
                    }));
                }

                return pending.Task;
            }

            DateTime now = DateTime.UtcNow;
            return Task.FromResult(new ProbeResult
            {
                Ttl = ttl,
                Sequence = 0,
                Destination = destination,
                Responder = IPAddress.Parse("10.0.0." + ttl.ToString(CultureInfo.InvariantCulture)),
                Status = IPStatus.TtlExpired,
                RoundTripTimeMs = 1,
                SentUtc = now,
                CompletedUtc = now,
            });
        }

        /// <summary>
        /// True when every hanging probe was told to stop. A real probe cannot be cancelled
        /// through <c>SendPingAsync</c> on net48, so this token is the only channel the service
        /// has for telling an abandoned send to tear itself down.
        /// </summary>
        public bool EveryHangingProbeWasToldToStop
        {
            get
            {
                lock (_gate)
                {
                    return _tokens.Count > 0 && _tokens.TrueForAll(t => t.IsCancellationRequested);
                }
            }
        }

        /// <summary>
        /// Faults every probe still in flight and releases this fake's reference to it, so the
        /// task is eligible for finalization. Anything that did not observe the fault raises
        /// <see cref="TaskScheduler.UnobservedTaskException"/> once it is collected.
        /// </summary>
        public void FaultAndReleasePending()
        {
            List<TaskCompletionSource<ProbeResult>> pending;
            lock (_gate)
            {
                pending = new List<TaskCompletionSource<ProbeResult>>(_pending);
                _pending.Clear();
            }

            foreach (TaskCompletionSource<ProbeResult> completion in pending)
            {
                completion.SetException(new InvalidOperationException(_faultMarker));
            }
        }
    }
}
