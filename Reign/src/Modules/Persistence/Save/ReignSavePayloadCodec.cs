using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Reign.Client.Persistence.Save
{
    public static class ReignSavePayloadCodec
    {
        private const string EnvelopePrefix = "reign-gzip-v1:";
        private const int MaximumChunkCharacters = 12000;

        // The module rename changed all eight keys together. A present current ledger,
        // including an empty one, owns the save. Never splice two generations together.
        internal static bool SyncWorldLedger(bool loading, Func<string, bool> sync)
        {
            bool current = sync("_Reign_");
            return loading && !current && sync("_reignBeta_");
        }

        public static List<string> Encode(string payload)
        {
            byte[] source = Encoding.UTF8.GetBytes(payload ?? string.Empty);
            byte[] compressed;
            using (MemoryStream output = new MemoryStream())
            {
                using (GZipStream gzip = new GZipStream(output, CompressionMode.Compress, true))
                    gzip.Write(source, 0, source.Length);
                compressed = output.ToArray();
            }

            string envelope = EnvelopePrefix + Convert.ToBase64String(compressed);
            List<string> chunks = new List<string>(
                Math.Max(1, (envelope.Length + MaximumChunkCharacters - 1) / MaximumChunkCharacters));
            for (int offset = 0; offset < envelope.Length; offset += MaximumChunkCharacters)
            {
                int length = Math.Min(MaximumChunkCharacters, envelope.Length - offset);
                string chunk = envelope.Substring(offset, length);
                AssertSafeChunk(chunk);
                chunks.Add(chunk);
            }
            return chunks;
        }

        public static string Decode(List<string> chunks)
        {
            if (chunks == null || chunks.Count == 0)
                throw new InvalidDataException("The Reign save payload has no chunks.");

            StringBuilder envelope = new StringBuilder();
            foreach (string chunk in chunks)
            {
                AssertSafeChunk(chunk);
                envelope.Append(chunk);
            }
            return DecodeEnvelope(envelope.ToString());
        }

#nullable enable
        public static T DecodeAuthoritativeState<T>(List<string>? chunks, string? legacyJson,
            Func<string, T?> deserialize, Func<T> emptyState) where T : class
        {
            // A present chunked ledger takes precedence over the old field, even when it cannot be read.
            string json;
            if (chunks is { Count: > 0 })
                json = Decode(chunks);
            else if (legacyJson == null || string.IsNullOrWhiteSpace(legacyJson))
                return emptyState();
            else
                json = legacyJson;

            return deserialize(json) ?? throw new InvalidDataException("A present Reign authority ledger has no state.");
        }
#nullable restore

        // One-time recovery for legacy unchunked entries that Bannerlord can read but
        // that exceed our smaller per-chunk limit. New saves always use Encode chunks.
        public static string DecodeLegacyArchiveEntry(string envelope)
        {
            if (envelope == null || Encoding.UTF8.GetByteCount(envelope) + sizeof(int) > short.MaxValue)
                throw new InvalidDataException("The legacy Reign save entry exceeds the Bannerlord archive limit.");
            return DecodeEnvelope(envelope);
        }

        private static string DecodeEnvelope(string value)
        {
            if (!value.StartsWith(EnvelopePrefix, StringComparison.Ordinal))
                throw new InvalidDataException("The Reign save payload format is not supported.");

            byte[] compressed = Convert.FromBase64String(value.Substring(EnvelopePrefix.Length));
            using (MemoryStream input = new MemoryStream(compressed))
            using (GZipStream gzip = new GZipStream(input, CompressionMode.Decompress))
            using (MemoryStream output = new MemoryStream())
            {
                gzip.CopyTo(output);
                return Encoding.UTF8.GetString(output.ToArray());
            }
        }

        private static void AssertSafeChunk(string chunk)
        {
            if (chunk == null)
                throw new InvalidDataException("A Reign save payload chunk is null.");
            int archiveEntryBytes = Encoding.UTF8.GetByteCount(chunk) + sizeof(int);
            if (archiveEntryBytes > MaximumChunkCharacters + sizeof(int))
                throw new InvalidDataException(
                    "A Reign save payload chunk exceeds the Bannerlord archive safety limit.");
        }
    }
}
