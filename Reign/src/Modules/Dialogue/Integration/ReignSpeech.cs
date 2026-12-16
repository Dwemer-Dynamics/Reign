using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Reign.Client.Platform.Integration;
using Newtonsoft.Json.Linq;
using TaleWorlds.CampaignSystem;

namespace Reign.Client.Dialogue.Integration
{
    // One optional local worker for the current foreground chat. Never replay a
    // stored line or send private lines, raw generation, model fields or credentials.
    internal sealed class ReignSpeech : IDisposable
    {
        private static ReignSpeech active;
        private readonly HashSet<string> heard = new HashSet<string>(StringComparer.Ordinal);
        private ReignServerClient.RequestFence fence;
        private Worker worker;
        private bool closed;
        private float untilCheck;

        // Applied only on the game thread by the existing gameplay-options refresh.
        // An older server has no speech block. Both opt-ins then stay disabled.
        internal static bool Enabled { get; private set; }
        internal static int NarratorIndex { get; private set; }
        internal static void ApplyOptions(JObject values)
        {
            bool On(string key) => values?[key]?.Type == JTokenType.Boolean && values.Value<bool>(key);
            Enabled = On("npcSpeechEnabled");
            var narrator = values?["actionNarrator"];
            NarratorIndex = narrator == null || (narrator.Type == JTokenType.String && (string)narrator == "female")
                ? 0 : narrator.Type == JTokenType.String && (string)narrator == "male" ? 1 : 2;
            ReignHttpTransport.StreamNanoDialogue = On("streamNanoDialogue");
            if (!Enabled) Mute();
        }

        private static void Mute() => active?.Stop();

        internal void Prepare()
        {
            try
            {
                if (closed || !Enabled) return;
                if (active != this) Mute();
                if (worker != null) return;
                fence = ReignServerClient.RequestFence.Capture();
                if (!fence.IsCurrent()) return;
                active = this;
                worker = new Worker();
            }
            catch (Exception) { Stop(); }
        }

        // Resolve only the reference while waiting for the authoritative reply.
        // No transcript, placeholder speech or NPC generation on this path.
        internal void Warm(Hero speaker)
        {
            try
            {
                if (closed || worker == null || active != this || speaker == null || speaker == Hero.MainHero ||
                    string.IsNullOrWhiteSpace(speaker.StringId) || !Enabled ||
                    !fence.IsCurrent()) return;
                worker.Warm(JsonConvert.SerializeObject(new
                {
                    type = "warm", hero = speaker.StringId, culture = speaker.Culture?.StringId ?? "",
                    female = speaker.IsFemale, origin = BirthRegion(speaker),
                    narrator = NarratorIndex
                }));
            }
            catch (Exception) { } // Optional, always recast at delivery.
        }

        internal void Tick(float dt)
        {
            if (worker == null || (untilCheck -= dt) > 0) return;
            untilCheck = 0.2f;
            try
            {
                if (!Enabled || !fence.IsCurrent()) Stop();
            }
            catch (Exception) { Stop(); }
        }

        internal void Say(Hero speaker, string text, string exchangeId, string audience, string participation)
        {
            try
            {
                if (closed || worker == null || active != this || speaker == null ||
                    ReferenceEquals(speaker, Hero.MainHero) || string.IsNullOrWhiteSpace(speaker.StringId) ||
                    string.IsNullOrWhiteSpace(exchangeId) || !Enabled ||
                    !fence.IsCurrent()) return;
                string request = BuildRequest(speaker, text, audience, participation,
                    NarratorIndex);
                if (request != null && heard.Add(exchangeId + "\n" + speaker.StringId))
                    worker.Enqueue(request);
            }
            catch (Exception) { Stop(); }
        }

        // Anchor regional accents to a birthplace, never a temporary visit,
        // current employer, spouse's clan or new owner of a settlement.
        internal static string BirthRegion(Hero hero)
        {
            var birth = hero?.BornSettlement;
            if (birth?.IsVillage == true) birth = birth.Village?.Bound;
            return birth?.StringId ?? "";
        }

        // Validate the entire accepted reply before enqueueing anything. Keep a
        // single queue slot and deadline for the NPC and all the narrator's lines.
        internal static string BuildRequest(Hero speaker, string raw, string audience, string participation,
            int narratorIndex)
        {
            if (participation != "speak" || !string.IsNullOrWhiteSpace(audience)) return null;
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 12000 ||
                raw.IndexOfAny(new[] { '[', ']', '{', '}', '<', '>', '~', '\u0060' }) >= 0 ||
                raw.Contains("**")) return null;

            string narrator = narratorIndex == 0 ? "female" : narratorIndex == 1 ? "male" : null;
            var parts = new List<object>();
            var dialogue = new List<string>();
            var segment = new StringBuilder();
            bool action = false;
            int aside = 0;
            void Flush()
            {
                string text = segment.ToString().Trim();
                segment.Clear();
                if (action && narrator == null) return;
                string key = text.Trim('.', '!', '?', ' ', '"').ToLowerInvariant();
                if (key == "silent" || key == "silence" || key == "quiet") return;
                foreach (char c in text)
                {
                    if (!char.IsLetter(c)) continue;
                    parts.Add(new { action, text });
                    if (!action) dialogue.Add(text);
                    return;
                }
            }

            foreach (char c in raw)
            {
                if (c == '(') { aside++; segment.Append(' '); continue; }
                if (c == ')') { if (--aside < 0) return null; continue; }
                if (aside != 0) continue;
                if (c == '*')
                {
                    Flush();
                    action = !action;
                    continue;
                }
                segment.Append(char.IsControl(c) ? ' ' : c);
            }
            if (action || aside != 0) return null;
            Flush();
            if (parts.Count == 0) return null;

            // Older workers see dialogue only. No action can fall back to the NPC.
            string request = JsonConvert.SerializeObject(new
            {
                type = "say", hero = speaker.StringId, culture = speaker.Culture?.StringId ?? "",
                female = speaker.IsFemale, origin = BirthRegion(speaker),
                text = string.Join(" ", dialogue), narrator,
                segments = parts.Count == dialogue.Count ? null : parts
            });
            return Encoding.UTF8.GetByteCount(request) <= 99998 ? request : null;
        }

        private void Stop()
        {
            if (active == this) active = null;
            var previous = worker;
            worker = null;
            previous?.Stop();
        }

        public void Dispose()
        {
            closed = true;
            Stop();
            heard.Clear();
        }

        private sealed class Worker
        {
            private readonly BlockingCollection<string> lines = new BlockingCollection<string>(8);
            private readonly CancellationTokenSource cancel = new CancellationTokenSource();

            internal Worker() { Task.Run((Action)Run); }
            internal void Enqueue(string line) { lines.TryAdd(line); }
            internal void Warm(string line) { if (lines.Count < 2) lines.TryAdd(line); }
            internal void Stop() { cancel.Cancel(); }

            private void Run()
            {
                try
                {
                    // Module/bin/Win64_Shipping_Client/Reign.dll. The optional
                    // voice pack is a sibling module with no SubModule.xml.
                    string bin = Path.GetDirectoryName(typeof(ReignSpeech).Assembly.Location);
                    string root = Path.GetFullPath(Path.Combine(bin, "..", "..", "..", "ReignSpeechRuntime"));
                    string python = Path.Combine(root, "engine", "python.exe");
                    if (!File.Exists(python) || !File.Exists(Path.Combine(root, "voice.py")))
                    {
                        ReignLog.Warn("NPC speech pack missing. Continuing with text.");
                        return;
                    }
                    if (cancel.IsCancellationRequested) return;
                    using (var process = new Process())
                    {
                        process.StartInfo = new ProcessStartInfo(python, "-IB voice.py --serve")
                        {
                            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
                            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                        };
                        process.OutputDataReceived += (s, e) =>
                        {
                            if (e.Data == "ready" || e.Data == "unavailable" ||
                                (e.Data != null && ((e.Data.StartsWith("clipReadyMs=", StringComparison.Ordinal)
                                    && int.TryParse(e.Data.Substring(12), out _))
                                || (e.Data.StartsWith("playbackStartMs=", StringComparison.Ordinal)
                                    && int.TryParse(e.Data.Substring(16), out _)))))
                                ReignLog.Info("NPC speech " + e.Data);
                        };
                        process.ErrorDataReceived += (s, e) => { }; // Never persist speech or library diagnostics.
                        process.EnableRaisingEvents = true;
                        process.Exited += (s, e) => cancel.Cancel();
                        if (!process.Start()) return;
                        try
                        {
                            process.BeginOutputReadLine();
                            process.BeginErrorReadLine();
                            using (var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true })
                            using (cancel.Token.Register(() => Task.Run(() => Terminate(process))))
                            {
                                foreach (var line in lines.GetConsumingEnumerable(cancel.Token))
                                    writer.WriteLine(line);
                            }
                        }
                        finally { Terminate(process); }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception) { ReignLog.Warn("Local NPC speech stopped. Continuing with text."); }
            }

            private static void Terminate(Process process)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception) { } // Closing our pipe independently ends playback.
            }
        }
    }
}
