using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Reign.Client.Platform.Integration
{
    internal static class ReignDialogueStreamReader
    {
        internal const string Header = "X-Reign-Dialogue-Stream";
        internal const string MediaType = "application/x-ndjson";
        private const int MaxPreviewFrames = 32;
        private const int MaxPreviewChars = 4096;
        private const int MaxFrameBytes = 16 * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly JsonLoadSettings JsonSettings = new JsonLoadSettings
        {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        };

        internal sealed class Final
        {
            internal Final(int status, JObject body, int frameChars)
            {
                Status = status;
                Body = body;
                FrameChars = frameChars;
            }

            internal int Status { get; }
            internal JObject Body { get; }
            internal int FrameChars { get; }
        }

        // Read complete bounded UTF-8 records. A final record is usable only
        // after EOF confirms that the server sent exactly one terminal outcome.
        internal static async Task<Final> ReadAsync(Stream input, Func<string, CancellationToken, Task> preview,
            CancellationToken cancellation)
        {
            byte[] chunk = new byte[8192];
            int expectedSequence = 1;
            string previous = string.Empty;
            Final final = null;
            using (var bytes = new MemoryStream(chunk.Length))
            {
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int count = await input.ReadAsync(chunk, 0, chunk.Length, cancellation).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    if (count == 0)
                    {
                        if (final != null && bytes.Length == 0) return final;
                        throw new IOException("Reign dialogue stream ended before a complete final record.");
                    }

                    for (int offset = 0; offset < count;)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (final != null) throw new IOException("Reign dialogue stream continued after its final record.");
                        int eol = Array.IndexOf(chunk, (byte)'\n', offset, count - offset);
                        int length = (eol < 0 ? count : eol) - offset;
                        if (length > MaxFrameBytes - bytes.Length)
                            throw new IOException("Reign dialogue stream record exceeded its size limit.");
                        bytes.Write(chunk, offset, length);
                        if (eol < 0) break;
                        offset = eol + 1;

                        int chars;
                        JObject frame = Parse(bytes, out chars);
                        bytes.SetLength(0);
                        if (frame.Count != 3 || frame["type"]?.Type != JTokenType.String)
                            throw new IOException("Reign dialogue stream record had an invalid shape.");
                        switch (frame.Value<string>("type"))
                        {
                            case "preview":
                                string text = frame["text"]?.Type == JTokenType.String ? frame.Value<string>("text") : null;
                                if (!IsInteger(frame["seq"], out long sequence) || sequence != expectedSequence
                                    || sequence > MaxPreviewFrames || string.IsNullOrWhiteSpace(text)
                                    || text.Length > MaxPreviewChars || text.Length <= previous.Length
                                    || !text.StartsWith(previous, StringComparison.Ordinal) || HasUnsafeControl(text))
                                    throw new IOException("Reign dialogue preview had an invalid sequence or text field.");
                                expectedSequence++;
                                previous = text;
                                cancellation.ThrowIfCancellationRequested();
                                if (preview != null) await preview(text, cancellation).ConfigureAwait(false);
                                break;
                            case "final":
                                if (!IsInteger(frame["status"], out long status) || status < 200 || status > 599
                                    || !(frame["body"] is JObject body))
                                    throw new IOException("Reign dialogue stream final record had an invalid status or body.");
                                final = new Final((int)status, body, chars);
                                break;
                            default:
                                throw new IOException("Reign dialogue stream record had an unknown type.");
                        }
                    }
                }
            }
        }

        private static bool IsInteger(JToken token, out long value)
        {
            if (token?.Type == JTokenType.Integer && (token as JValue)?.Value is long integer)
            {
                value = integer;
                return true;
            }
            value = 0;
            return false;
        }

        private static bool HasUnsafeControl(string value)
        {
            foreach (char ch in value)
                if (char.IsControl(ch) && ch != '\n' && ch != '\t') return true;
            return false;
        }

        private static JObject Parse(MemoryStream bytes, out int chars)
        {
            try
            {
                string text = Utf8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
                chars = text.Length;
                using (var reader = new JsonTextReader(new StringReader(text)) { MaxDepth = 64 })
                {
                    var result = JObject.Load(reader, JsonSettings);
                    if (reader.Read()) throw new IOException("Reign dialogue stream record contained extra JSON.");
                    return result;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is DecoderFallbackException)
            {
                throw new IOException("Reign dialogue stream record could not be decoded.");
            }
        }
    }
}
