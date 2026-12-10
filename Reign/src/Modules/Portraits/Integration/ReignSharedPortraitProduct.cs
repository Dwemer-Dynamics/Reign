using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ReignPortraits;

namespace Reign.Client.Portraits.Integration
{
    internal static class ReignSharedPortraitProduct
    {
        private static readonly string[] ProductFiles = { "portrait.png", PortraitDerivativeCore.ThumbnailFileName,
            PortraitDerivativeCore.PartyThumbnailFileName, PortraitDerivativeCore.PortraitFileName,
            PortraitDerivativeCore.ZoomFileName, PortraitDerivativeCore.ManifestFileName };
        private static readonly ConcurrentDictionary<string, Lazy<Dictionary<string, (long Bytes, string Sha)>>> Inventories =
            new ConcurrentDictionary<string, Lazy<Dictionary<string, (long Bytes, string Sha)>>>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, (long MasterLength, long MasterTime, long ReceiptTime, bool Matches)> LegacySeeds =
            new ConcurrentDictionary<string, (long MasterLength, long MasterTime, long ReceiptTime, bool Matches)>(StringComparer.Ordinal);

        internal static string AuthoredCastKey(string castId, int generation, bool initialized, string savedHeroId, string heroId) =>
            initialized && generation == 0 && !string.IsNullOrEmpty(heroId) && savedHeroId == heroId
            && Regex.IsMatch(castId ?? "", @"\Areign_tavern_[A-Za-z0-9_]+\z") ? castId : null;

        // Applies only to the original local copies written by the retired importer.
        internal static bool IsLegacyTavernCopy(string master, string cacheKey, string campaign, string hero, string castId, bool verifyNow = false)
        {
            try
            {
                var receiptFile = new FileInfo(Path.Combine(Path.GetDirectoryName(master), ".tavern_seed.json"));
                var masterFile = new FileInfo(master);
                if (!receiptFile.Exists || !masterFile.Exists) return false;
                string key = master + "|" + campaign + "|" + hero + "|" + castId + "|" + cacheKey;
                var state = (masterFile.Length, masterFile.LastWriteTimeUtc.Ticks, receiptFile.LastWriteTimeUtc.Ticks);
                if (!verifyNow && LegacySeeds.TryGetValue(key, out var saved)
                    && (saved.MasterLength, saved.MasterTime, saved.ReceiptTime) == state) return saved.Matches;
                JObject receipt = JObject.Parse(File.ReadAllText(receiptFile.FullName));
                bool matches = receipt.Value<string>("schema") == "reign-tavern-portrait-seed-v1"
                    && receipt.Value<string>("castId") == castId && receipt.Value<string>("heroStringId") == hero
                    && receipt.Value<string>("cacheKey") == cacheKey && receipt.Value<string>("campaignId") == campaign
                    && HashMatches(master, receipt.Value<string>("masterSha256"));
                LegacySeeds[key] = (state.Item1, state.Item2, state.Item3, matches);
                return matches;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            { return false; }
        }

        // Checkout and deployment can change mtimes. The shared inventory binds the exact
        // master, derivatives, and manifest, so use the approved derivatives without rewriting them.
        internal static bool TryUsePackagedDerivatives(string sharedRoot, string sourcePath, string outputDirectory,
            PortraitDerivativeManifestV2 manifest)
        {
            if (manifest == null || !string.Equals(Path.GetFileName(sourcePath), "portrait.png", StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                var source = new FileInfo(sourcePath);
                var folder = new DirectoryInfo(outputDirectory);
                var root = new DirectoryInfo(sharedRoot);
                if (!string.Equals(source.DirectoryName, folder.FullName, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(folder.Parent?.FullName, root.FullName, StringComparison.OrdinalIgnoreCase)
                    || manifest.SourceLength != source.Length) return false;
                var inventory = Inventories.GetOrAdd(root.FullName, path =>
                    new Lazy<Dictionary<string, (long Bytes, string Sha)>>(() => ReadInventory(path))).Value;
                foreach (string file in ProductFiles)
                {
                    string path = Path.Combine(folder.FullName, file);
                    if (!inventory.TryGetValue(folder.Name + "/" + file, out var entry) || !File.Exists(path)
                        || new FileInfo(path).Length != entry.Bytes || !HashMatches(path, entry.Sha)) return false;
                }
                manifest.SourcePath = source.FullName;
                manifest.SourceLastWriteUtcTicks = source.LastWriteTimeUtc.Ticks;
                return PortraitDerivativeCore.IsCurrentV2(manifest, source.FullName, folder.FullName);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException
                || ex is ArgumentException || ex is InvalidOperationException || ex is InvalidDataException)
            { return false; }
        }

        private static Dictionary<string, (long Bytes, string Sha)> ReadInventory(string sharedRoot)
        {
            JObject inventory = JObject.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(sharedRoot), "shared-portrait-inventory.json")));
            if (inventory.Value<string>("schema") != "reign-shared-content-inventory-v1"
                || inventory.Value<string>("root") != "_shared" || !(inventory["files"] is JArray files))
                throw new InvalidDataException("Invalid shared portrait inventory.");
            var entries = new Dictionary<string, (long Bytes, string Sha)>(StringComparer.OrdinalIgnoreCase);
            foreach (JObject file in files)
                entries.Add(file.Value<string>("path"), (file.Value<long>("bytes"), file.Value<string>("sha256")));
            return entries;
        }

        private static bool HashMatches(string path, string expected)
        {
            if (string.IsNullOrEmpty(expected) || expected.Length != 64) return false;
            using var stream = File.OpenRead(path);
            using var sha = SHA256.Create();
            return string.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase);
        }
    }
}
