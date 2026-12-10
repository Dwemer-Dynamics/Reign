using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Platform.Integration;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace Reign.Client.Persistence.Integration
{
    internal static class ReignWitnessRollbackCopy
    {
        private static bool ValidDestination(string campaign, string point) =>
            !string.IsNullOrWhiteSpace(campaign) && campaign.Length <= 192
            && campaign.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
            && Guid.TryParseExact(point, "N", out _);

        internal static bool ConfirmUnwritten(string campaign, string point)
        {
            if (!ValidDestination(campaign, point)) return false;
            // File.Exists also returns false for denied access. Enumerate from the known installation
            // so only a readable parent directory can establish that a child is absent.
            string parent = Path.GetFullPath(BasePath.Name);
            foreach (string segment in new[] { "ReignRollbacks", "WitnessPolicy", campaign })
            {
                string child = Directory.EnumerateFileSystemEntries(parent, segment).SingleOrDefault();
                if (child == null) return true;
                var flags = File.GetAttributes(child);
                if ((flags & FileAttributes.Directory) == 0 || (flags & FileAttributes.ReparsePoint) != 0) return false;
                parent = child;
            }
            return !Directory.EnumerateFileSystemEntries(parent, point + ".sav*").Any();
        }

        internal static async Task<JObject> Capture(string campaign, string point, string name, Func<bool> owns)
        {
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || !ValidDestination(campaign, point)) return null;
            string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Mount and Blade II Bannerlord", "Game Saves", name + ".sav");
            string directory = Path.Combine(BasePath.Name, "ReignRollbacks", "WitnessPolicy", campaign);
            string destination = Path.Combine(directory, point + ".sav");
            // Opening the native file read-only prevents replacement between its metadata check and the copy.
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool matches = await ReignMainThread.InvokeAsync(() =>
            {
                var metadata = MBSaveLoad.GetSaveFileWithName(name)?.MetaData;
                return owns() && metadata != null && metadata["ReignCampaignId"] == campaign
                    && metadata["ReignSavePointId"] == point && metadata["ReignSavePointRegistered"] == "true";
            }).ConfigureAwait(false);
            if (!matches || input.Length == 0) return null;
            Directory.CreateDirectory(directory);
            string hash = Digest(input);
            if (!File.Exists(destination))
            {
                // Keep space bounded even when acknowledgments are lost. A previous verified copy belongs to its save.
                if (Directory.EnumerateFiles(directory, "*.sav").Take(2).Count() >= 2) return null;
                string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        input.Position = 0;
                        input.CopyTo(output);
                        output.Flush(true);
                    }
                    using (var verify = File.OpenRead(temporary))
                        if (verify.Length != input.Length || Digest(verify) != hash) throw new IOException("Native rollback copy verification failed.");
                    try { File.Move(temporary, destination); }
                    catch (IOException) when (File.Exists(destination)) { }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            using (var retained = File.OpenRead(destination))
                if (retained.Length != input.Length || Digest(retained) != hash) throw new IOException("A different native rollback occupies this checkpoint.");
            return new JObject { ["campaignId"] = campaign, ["savePointId"] = point, ["bytes"] = input.Length, ["sha256"] = hash };
        }

        private static string Digest(Stream input)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }
    }
}
