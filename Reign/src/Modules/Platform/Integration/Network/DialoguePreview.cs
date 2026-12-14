using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Reign.Client.Platform.Integration
{
    internal static class DialoguePreview
    {
        // Reuse existing health checks. An unknown peer still gets the versioned offer
        // and can simply return JSON. A negative result expires after an in-place upgrade.
        private static readonly object CapabilityLock = new object();
        private static string legacyEndpoint;
        private static long legacyUntil;

        internal static void ObserveHealth(string endpoint, JObject health)
        {
            if (string.IsNullOrEmpty(endpoint) || health?["service"]?.ToString() != "BannerlordReignServer") return;
            lock (CapabilityLock)
            {
                if (health["dialoguePreviewVersion"]?.ToString() == "1")
                {
                    if (legacyEndpoint == endpoint) legacyEndpoint = null;
                    return;
                }
                legacyEndpoint = endpoint;
                legacyUntil = System.Diagnostics.Stopwatch.GetTimestamp() + 60L * System.Diagnostics.Stopwatch.Frequency;
            }
        }

        internal static bool CanOffer(string endpoint)
        {
            lock (CapabilityLock)
                return legacyEndpoint != endpoint || System.Diagnostics.Stopwatch.GetTimestamp() >= legacyUntil;
        }

        // The existing local owner travels with exactly one turn, never on the wire.
        internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Func<bool>, Func<Task>> Observers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Func<bool>, Func<Task>>();

        internal static async Task<string> ReadAsync(HttpResponseMessage response, Func<Task> show, TimeSpan remaining)
        {
            // ResponseHeadersRead ends HttpClient's timeout at the headers. Close the stream
            // on expiry because .NET Framework StreamReader has no cancellable async reads.
            using (var deadline = new CancellationTokenSource(remaining))
            using (deadline.Token.Register(response.Dispose))
            {
                try
                {
                    string body = await ReadBodyAsync(response, show).ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                    return body;
                }
                catch (Exception ex) when (deadline.IsCancellationRequested)
                {
                    throw new OperationCanceledException("Reign response timed out.", ex, deadline.Token);
                }
            }
        }

        private static async Task<string> ReadBodyAsync(HttpResponseMessage response, Func<Task> show)
        {
            if (show == null || !response.IsSuccessStatusCode
                || response.Content?.Headers.ContentType?.MediaType != "application/x-reign-preview")
                return await ReignHttpTransport.ReadBodyAsync(response).ConfigureAwait(false);

            using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync().ConfigureAwait(false)))
            {
                string frame = await reader.ReadLineAsync().ConfigureAwait(false);
                if (frame == null || frame.Length > 32768) throw new IOException("Invalid conversation preview frame.");
                try
                {
                    string text = JObject.Parse(frame).Value<string>("preview");
                    if (!string.IsNullOrWhiteSpace(text) && text.Length <= 3000) await show().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // A view may close while the request is in flight. Always drain
                    // the authoritative result for journal and receipt handling.
                    ReignLog.Info("Dialogue preview skipped: " + ex.GetType().Name);
                }
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
        }
    }
}
