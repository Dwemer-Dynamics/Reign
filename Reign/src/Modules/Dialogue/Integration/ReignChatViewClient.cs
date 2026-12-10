using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using AIPortraits;
using Newtonsoft.Json.Linq;
using Reign.Client.Campaign;
using Reign.Client.UI.EventArt;
using TaleWorlds.CampaignSystem;
using static Reign.Client.Platform.Integration.ReignServerClient;
using Reign.Client.Characters.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Portraits.UI;
using Reign.Client.WorldSimulation.Campaign;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Dialogue.Integration
{
    internal static class ReignChatViewClient
    {
        public static Task<JObject> PostChatViewAsync(string action, JObject payload) => PostJsonAsync("/chat-view/" + action, payload);

        private static readonly Dictionary<string, string[]> Archives = new Dictionary<string, string[]>();

        internal static JObject Scope(string session = "") => new JObject
        {
            ["campaignId"] = ReignCampaignIdentity.CurrentCampaignId(),
            ["timelineId"] = ReignServices.WorldHistory?.TimelineId ?? "main",
            ["playerId"] = Hero.MainHero?.StringId ?? "", ["sessionId"] = session ?? "", ["worldDay"] = CampaignTime.Now.ToDays
        };

        private static string ScopeKey(JObject scope) => Hash(Encoding.UTF8.GetBytes((scope.Value<string>("campaignId") ?? "")
            + "|" + (scope.Value<string>("timelineId") ?? "") + "|" + (scope.Value<string>("playerId") ?? "")));

        internal static string[] ArchiveFiles
        {
            get { lock (Archives) { return Archives.TryGetValue(ScopeKey(Scope()), out string[] files) ? files.ToArray() : new string[0]; } }
        }

        internal static void ClearArchive()
        { lock (Archives) Archives.Remove(ScopeKey(Scope())); }

        internal static async Task RefreshArchiveAsync()
        {
            var archive = await ReignMainThread.InvokeAsync(() => (Scope: Scope(), Game: ReignMainThread.CurrentGameScope,
                Server: ReignServerEndpoint.ConfiguredBaseUrl())).ConfigureAwait(false);
            JObject scope = archive.Scope;
            string key = ScopeKey(scope);
            bool OwnsArchive() => ReferenceEquals(ReignMainThread.CurrentGameScope, archive.Game)
                && ReignServerEndpoint.ConfiguredBaseUrl() == archive.Server && ScopeKey(Scope()) == key;
            var files = new List<string>();
            foreach (JObject entry in await ReadEntriesAsync(scope, "archive").ConfigureAwait(false))
            {
                if (entry.Value<string>("status") != "ready") continue;
                JObject itemScope = (JObject)scope.DeepClone(); itemScope["sessionId"] = entry.Value<string>("sessionId") ?? "";
                JObject ready = await DownloadAsync(itemScope, entry, OwnsArchive).ConfigureAwait(false);
                files.Add(ready.Value<string>("localPath"));
            }
            await ReignMainThread.InvokeAsync(() =>
            {
                if (!OwnsArchive()) return;
                lock (Archives) Archives[key] = files.ToArray();
            }).ConfigureAwait(false);
        }

        internal static async Task<List<JObject>> ReadEntriesAsync(JObject scope, string action = "list")
        {
            var entries = new List<JObject>();
            int offset = 0;
            do
            {
                JObject page = (JObject)scope.DeepClone(); page["offset"] = offset;
                JObject result = await ReignChatViewClient.PostChatViewAsync(action, page).ConfigureAwait(false);
                Check(result);
                entries.AddRange((result["entries"] as JArray ?? new JArray()).OfType<JObject>());
                int next = result.Value<int?>("nextOffset") ?? -1;
                if (next != -1 && next <= offset) throw new InvalidDataException("The image archive returned an invalid continuation.");
                offset = next;
                if (entries.Count > 10000) throw new InvalidDataException("The image archive exceeds the supported book size.");
            } while (offset >= 0);
            return entries;
        }

        internal static async Task<JObject> ReadStateAsync(JObject scope, string id, bool includeImage, Func<bool> owns)
        {
            if (string.IsNullOrEmpty(id) || id.Length != 64 || id.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("The scene identity is invalid.");

            JObject query = (JObject)scope.DeepClone();
            query["jobId"] = id;
            query["includeImage"] = includeImage;
            Task<bool> IsCurrent() => ReignMainThread.InvokeAsync(owns);
            string unavailable = includeImage
                ? "The View image was ready, but Reign could not download it. Reopen the conversation or image archive to retrieve it."
                : "Reign could not check this View image. It may still be processing. Reopen the conversation to check it.";

            // This route can recover an already-rendered job's publication. It never asks a provider to render again.
            for (int attempt = 1; ; attempt++)
            {
                if (!await IsCurrent().ConfigureAwait(false))
                    throw new OperationCanceledException("The View job belongs to a different conversation.");
                JObject result;
                try
                {
                    result = await PostJsonAsync("/chat-view/state", query, IsCurrent).ConfigureAwait(false);
                }
                catch (Exception ex) when (IsRetryableStateFailure(ex))
                {
                    if (attempt == 3) throw new InvalidOperationException(unavailable, ex);
                    // The shared endpoint circuit waits five seconds after one failure, then ten.
                    await Task.Delay(TimeSpan.FromSeconds(6 * attempt)).ConfigureAwait(false);
                    continue;
                }
                catch (ReignHttpTransport.UnknownMutationOutcomeException ex)
                {
                    throw new InvalidOperationException(unavailable, ex);
                }
                if (!await IsCurrent().ConfigureAwait(false))
                    throw new OperationCanceledException("The View job belongs to a different conversation.");
                Check(result);
                if (result.Value<string>("jobId") != id || result.Value<string>("sessionId") != scope.Value<string>("sessionId"))
                    throw new InvalidDataException("Reign returned a different View job.");
                return result;
            }
        }

        private static bool IsRetryableStateFailure(Exception error)
        {
            // The shared POST transport wraps connection loss, malformed replies and ambiguous HTTP refusals alike.
            // Retry only connection/read failures here. Process a structured View refusal once.
            if (error is ReignHttpTransport.UnknownMutationOutcomeException) error = error.InnerException;
            return error is IOException || ReignServerEndpoint.IsTransportFailure(error);
        }

        internal static async Task<JObject> DownloadAsync(JObject scope, JObject entry, Func<bool> owns)
        {
            string id = entry.Value<string>("jobId") ?? "", expectedHash = entry.Value<string>("imageSha256") ?? "";
            if (id.Length != 64 || id.Any(c => !Uri.IsHexDigit(c)) || expectedHash.Length != 64)
                throw new InvalidDataException("The scene identity is invalid.");
            string folder = Path.Combine(MemoryService.MemoriesDir, "View", ScopeKey(scope));
            string path = Path.Combine(folder, id + ".png"), inline = Path.Combine(folder, id + "_inline.png");
            byte[] bytes = File.Exists(path) ? File.ReadAllBytes(path) : null;
            if (bytes == null || Hash(bytes) != expectedHash)
            {
                JObject result = await ReadStateAsync(scope, id, true, owns).ConfigureAwait(false);
                if (result.Value<string>("status") != "ready")
                {
                    string error = result.Value<string>("error");
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "The View image is no longer ready." : error);
                }
                if (result.Value<string>("imageSha256") != expectedHash)
                    throw new InvalidDataException("The View image changed before it could be downloaded.");
                string encoded = result.Value<string>("imageBase64") ?? "";
                if (encoded.Length > 90 * 1024 * 1024) throw new InvalidDataException("The image is too large.");
                bytes = Convert.FromBase64String(encoded);
                if (Hash(bytes) != expectedHash) throw new InvalidDataException("The scene did not pass its integrity check.");
                byte[] pixels = PngReencode.DecodeToRgba(bytes, out int width, out int height);
                if (pixels == null || (long)width * 2 != (long)height * 3 || width > 8192 || height > 8192)
                    throw new InvalidDataException("The scene is not a supported 3:2 image.");
                Directory.CreateDirectory(folder);
                WriteAtomic(path, bytes);
            }
            if (!File.Exists(inline))
            {
                byte[] rgba = PngReencode.DecodeToRgba(bytes, out int width, out int height);
                const int tw = 768, th = 512;
                var small = new byte[tw * th * 4];
                for (int y = 0; y < th; y++) for (int x = 0; x < tw; x++)
                {
                    int sx = Math.Min(width - 1, x * width / tw), sy = Math.Min(height - 1, y * height / th);
                    Buffer.BlockCopy(rgba, (sy * width + sx) * 4, small, (y * tw + x) * 4, 4);
                }
                WriteAtomic(inline, PngEncoder.EncodeRgba(small, tw, th));
            }
            string caption = (entry.Value<string>("caption") ?? "A remembered scene.").Replace('\r', ' ').Replace('\n', ' ');
            WriteAtomic(Path.ChangeExtension(path, ".txt"), Encoding.UTF8.GetBytes("Title: " + caption + "\nDescription: " + caption + "\n"));
            var ready = (JObject)entry.DeepClone(); ready["localPath"] = path;
            await ReignMainThread.InvokeAsync(() =>
            {
                if (!owns()) throw new OperationCanceledException("The View image belongs to a different conversation.");
                ready["imageId"] = ReignEventArtTextureFactory.BuildMemorySceneImageId(inline);
                ready["fullImageId"] = ReignEventArtTextureFactory.BuildMemorySceneImageId(path);
            }).ConfigureAwait(false);
            return ready;
        }

        private static void WriteAtomic(string path, byte[] bytes)
        {
            ReignChatViewCacheFile.WriteAtomic(path, bytes);
        }

        private static string Hash(byte[] bytes)
        { using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant(); }

        internal static void Check(JObject response)
        { if (response?.Value<bool?>("ok") != true) throw new InvalidOperationException(response?.Value<string>("error") ?? "View could not contact the Reign server."); }
    }
}
