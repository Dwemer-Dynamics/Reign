param([Parameter(Mandatory)][string]$Workspace)
$ErrorActionPreference = 'Stop'
$integration = Join-Path $Workspace 'Reign/src/Modules/Platform/Integration'
$contracts = Join-Path $Workspace 'ReignServer/shared/Reign.Core.Contracts/Platform'
$probe = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Dialogue.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Settings;

namespace Reign.Client.Platform.Settings
{
    // Each fixture runs outside the game, with a task-owned endpoint setting.
    internal sealed class ReignSettings
    {
        internal static ReignSettings Instance { get; } = new ReignSettings();
        internal string LocalServerUrl { get; set; }
    }
}

namespace Reign.Client.Platform.Integration
{
    internal static class ReignLog
    {
        internal static void Info(string message) { }
        internal static void Warn(string message) { }
    }
    internal static class ReignServerClient
    {
        internal sealed class RequestFence
        {
            internal static RequestFence Capture() => new RequestFence();
            internal bool IsCurrent() => true;
        }
    }

    internal static class ReignMainThread
    {
        internal sealed class GameScope { internal bool Closed { get; set; } }
    }

    internal static class ReignRequestOwnership
    {
        internal static Task EnsureAsync(Func<bool> owner, string stage, ReignMainThread.GameScope scope = null)
        {
            if (scope?.Closed == true || (owner != null && !owner())) throw new OperationCanceledException(stage);
            return Task.CompletedTask;
        }
    }
}

namespace Reign.Core.Contracts.Platform
{
    // Only the common version number is needed by the real handshake handler.
    internal static class ReignInstallation { public const int SupportedProtocol = 1; }
}

namespace TaleWorlds.CampaignSystem
{
    internal sealed class Hero
    {
        internal static Hero MainHero => null;
        internal string StringId { get; set; } = "dummy";
        internal Hero BornSettlement { get; set; }
        internal Hero CurrentSettlement { get; set; }
        internal bool IsVillage { get; set; }
        internal Hero Village { get; set; }
        internal Hero Bound { get; set; }
        internal Hero Culture => null;
        internal bool IsFemale => false;
    }
}

public static class ReignClientTransportProbe
{
    private const string Default = "http://127.0.0.1:8089";
    private const string Alias = "http://localhost:8089";
    private const string OtherBackend = "http://127.0.0.1:8099";

    public static async Task Run()
    {
        await Check("gameplay preferences control speech and independent streaming", () =>
        {
            ReignSpeech.ApplyOptions(null);
            Require(!ReignSpeech.Enabled && !ReignHttpTransport.StreamNanoDialogue, "legacy server opt-ins");
            var options = new JObject { ["npcSpeechEnabled"] = true, ["streamNanoDialogue"] = false };
            ReignSpeech.ApplyOptions(options);
            Require(ReignSpeech.Enabled && ReignSpeech.NarratorIndex == 0, "female default");
            foreach (var name in new[] { "male", "off", "female" })
            {
                options["actionNarrator"] = name;
                ReignSpeech.ApplyOptions(options);
                Require(ReignSpeech.NarratorIndex == (name == "female" ? 0 : name == "male" ? 1 : 2)
                    && !ReignHttpTransport.StreamNanoDialogue, "narrator selection");
            }
            options["npcSpeechEnabled"] = false;
            options["streamNanoDialogue"] = true;
            ReignSpeech.ApplyOptions(options);
            Require(!ReignSpeech.Enabled && ReignHttpTransport.StreamNanoDialogue, "independent streaming");
            options["npcSpeechEnabled"] = "true";
            options["streamNanoDialogue"] = 1;
            options["actionNarrator"] = "other";
            ReignSpeech.ApplyOptions(options);
            Require(!ReignSpeech.Enabled && !ReignHttpTransport.StreamNanoDialogue && ReignSpeech.NarratorIndex == 2, "malformed preferences");
            ReignSpeech.ApplyOptions(null);
            return Task.CompletedTask;
        });

        await Check("streamed mutation loses response after application and ignores a cached peer", async () =>
        {
            Require(!ReignHttpTransport.StreamNanoDialogue, "streaming requires explicit opt-in");
            Configure(Alias, OtherBackend);
            using (var sample = new FakeWire(request => Reply(HttpStatusCode.OK,
                request.Headers.Contains("X-Reign-Nano-Stream") ? "{\"stream\":true}" : "{\"stream\":false}")))
            using (var http = Client(sample))
            {
                ReignHttpTransport.StreamNanoDialogue = true;
                try
                {
                    Require((bool)(await Post(http, "/dialogue/respond"))["stream"], "foreground opt-in missing");
                    Require(!(bool)(await Post(http, "/actions/report"))["stream"], "unrelated actions cannot stream");
                }
                finally { ReignHttpTransport.StreamNanoDialogue = false; }
            }
            long tick = TimeSpan.TicksPerSecond;
            Require(!ReignHttpTransport.ActionCadence.Due(tick, tick, true, true, false), "idle queue");
            Require(ReignHttpTransport.ActionCadence.Due(10 * tick, tick, true, true, false), "fallback poll");
            Require(ReignHttpTransport.ActionCadence.Due(tick, tick, false, true, false), "legacy server");
            Require(ReignHttpTransport.ActionCadence.Due(tick, tick, true, true, true), "queue wake");
            Require(ReignHttpTransport.ActionCadence.Due(tick, tick, true, false, false), "time advanced");
            var stalled = new TaskCompletionSource<bool>();
            await Throws<OperationCanceledException>(() => ReignHttpTransport.BoundAdmissionAsync(stalled.Task, 30));
            stalled.SetResult(true);
            await ReignHttpTransport.BoundAdmissionAsync(Task.CompletedTask, 30);

            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => throw new TimeoutException("lost reply after receipt")))
            using (var client = Client(wire))
            {
                var error = await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(
                    () => Post(client, "/dialogue/respond?private=sentinel"));
                Require(error.Message.Contains("unknown_outcome") && !error.Message.Contains("sentinel"), "unhelpful or overbroad diagnostic");
                Require(error.InnerException is TimeoutException, "lost original failure");
                wire.Expect("POST " + Alias + "/dialogue/respond");
            }
        });

        await Check("speech accepts only new public spoken text", () =>
        {
            var town = new TaleWorlds.CampaignSystem.Hero { StringId = "town_ES1" };
            var actor = new TaleWorlds.CampaignSystem.Hero { CurrentSettlement = town };
            JObject Request(string text, int choice = 0, string audience = "", string mode = "speak")
            {
                var row = Reign.Client.Dialogue.Integration.ReignSpeech.BuildRequest(actor, text, audience, mode, choice);
                return row == null ? null : JObject.Parse(row);
            }
            string Visible(string value, string audience = "", string mode = "speak") =>
                (string)Request(value, 2, audience, mode)?["text"] ?? "";
            string Region() => Reign.Client.Dialogue.Integration.ReignSpeech.BirthRegion(actor);
            Require(Region() == "", "visitor treated as resident");
            actor.BornSettlement = town;
            actor.CurrentSettlement = null;
            Require(Region() == "town_ES1", "lost region on leaving");
            actor.BornSettlement = new TaleWorlds.CampaignSystem.Hero { IsVillage = true };
            Require(Region() == "", "invalid village fallback");
            actor.BornSettlement.Village = new TaleWorlds.CampaignSystem.Hero { Bound = town };
            Require(Region() == "town_ES1", "village did not use bound settlement");
            Require(Visible("Welcome. *She turns.*") == "Welcome.", "lost greeting");
            Require(Visible("Yes. (aside)") == "Yes.", "parenthetical");
            Require(Visible("*nods*") == "" && Visible("*incomplete") == "", "action");
            Require(Visible("silent") == "" && Visible("...") == "", "silence");
            Require(Visible("Secret", "npc") == "" && Visible("Secret", "", "quiet") == "", "private turn");
            Require(Visible("[status]") == "" && Visible("{\"reply\":\"hidden\"}") == "", "metadata");
            foreach (int choice in new[] { 0, 1 })
            {
                var mixed = Request("*She turns.* Hello. *She smiles.* Stay.", choice);
                Require((string)mixed["narrator"] == (choice == 0 ? "female" : "male"), "narrator choice");
                Require((string)mixed["text"] == "Hello. Stay.", "old pack read action");
                Require(mixed["segments"].Select(x => (bool)x["action"] + ":" + (string)x["text"])
                    .SequenceEqual(new[] { "True:She turns.", "False:Hello.", "True:She smiles.", "False:Stay." }), "order");
                Require((string)Request("*nods*", choice)["segments"][0]["text"] == "nods", "action only");
                Require(Request("*hidden*", choice, "npc") == null && Request("*hidden*", choice, "", "quiet") == null,
                    "narrated private or quiet turn");
                Require(Request("Hello *unfinished", choice) == null && Request("Yes. *[status]*", choice) == null,
                    "partial or structured reply");
                Require(!Request("Yes. (private) *nods (secret)*", choice).ToString().Contains("secret") &&
                    Request("(aside *hidden*)", choice) == null, "aside leak");
            }
            Require(Request("*nods*", 2) == null && Request("*nods*", -1) == null, "off");
            Require((string)Request("Hi. *nods* Bye.", 2)["text"] == "Hi. Bye.", "off changed speech");
            return Task.CompletedTask;
        });

        await Check("stalled POST after headers has unknown outcome and only one dispatch", async () =>
        {
            Configure(Alias, Default);
            var body = new StalledBody();
            using (var wire = new FakeWire(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = body }))
            using (var client = Client(wire))
            {
                client.Timeout = TimeSpan.FromMilliseconds(350);
                var sent = Throws<ReignHttpTransport.UnknownMutationOutcomeException>(
                    () => Post(client, "/dialogue/respond"));
                Require(await Task.WhenAny(sent, Task.Delay(5000)) == sent, "body never timed out");
                Require((await sent).InnerException is OperationCanceledException, "wrong outcome");
                Require(body.Disposed, "response still open");
                wire.Expect("POST " + Alias + "/dialogue/respond");
            }
        });

        await Check("dialogue preview arrives before a fragmented final and commits once", async () =>
        {
            Configure(Alias, Default);
            var preview = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var texts = new List<string>();
            int accepted = 0;
            var body = new DialogueBody(
                "{\"type\":\"preview\",\"seq\":1,\"text\":\"Salut, Éowyn.\"}\n",
                "{\"type\":\"preview\",\"seq\":2,\"text\":\"Salut, Éowyn. Venez.\"}\n"
                + "{\"type\":\"final\",\"status\":200,\"body\":{\"ok\":true,\"reply\":\"The accepted reply.\"}}\n");
            using var wire = new FakeWire(request =>
            {
                Require(request.Headers.Contains("X-Reign-Nano-Stream"), "provider opt-in missing");
                Require(request.Headers.GetValues("X-Reign-Dialogue-Stream").Single() == "1", "wire opt-in missing");
                var content = new StreamContent(body);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-ndjson");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });
            using var client = Client(wire);
            ReignHttpTransport.StreamNanoDialogue = true;
            try
            {
                var pending = ReignHttpTransport.PostAsync("/dialogue/respond", new JObject(), null, null, false,
                    final => { accepted++; Require((string)final["reply"] == "The accepted reply.", "wrong final"); return Task.CompletedTask; },
                    client, dialoguePreview: (text, cancellation) =>
                    {
                        texts.Add(text);
                        preview.TrySetResult(text);
                        return Task.CompletedTask;
                    });
                Require(await Task.WhenAny(preview.Task, pending, Task.Delay(3000)) == preview.Task, "preview never arrived");
                Require(await preview.Task == "Salut, Éowyn.", "fragmented UTF-8 was corrupted");
                Require(!pending.IsCompleted && accepted == 0, "preview committed early");
                body.Release();
                var final = await pending;
                Require((string)final["reply"] == "The accepted reply." && accepted == 1, "final was omitted or duplicated");
                Require(texts.SequenceEqual(new[] { "Salut, Éowyn.", "Salut, Éowyn. Venez." }), "wrong cumulative prefix");
                wire.Expect("POST " + Alias + "/dialogue/respond");
            }
            finally { ReignHttpTransport.StreamNanoDialogue = false; }
        });

        await Check("dialogue incomplete duplicate and corrupted frames never acknowledge", async () =>
        {
            const string first = "{\"type\":\"preview\",\"seq\":1,\"text\":\"Hello.\"}\n";
            const string final = "{\"type\":\"final\",\"status\":200,\"body\":{\"ok\":true}}\n";
            ReignHttpTransport.StreamNanoDialogue = true;
            try
            {
                foreach (string broken in new[] { first, first + first + final, first + "{bad}\n", final + final,
                    final.TrimEnd('\n'), first + "{\"type\":\"preview\",\"seq\":2,\"text\":\"Different.\"}\n" + final,
                    "{\"type\":\"preview\",\"seq\":1,\"text\":\"Hello\",\"secret\":\"hidden\"}\n" + final,
                    "{\"type\":\"preview\",\"seq\":1,\"seq\":1,\"text\":\"Hello\"}\n" + final })
                {
                    Configure(Alias, Default);
                    int accepted = 0;
                    using var wire = new FakeWire(_ => new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(broken, System.Text.Encoding.UTF8, "application/x-ndjson")
                    });
                    using var client = Client(wire);
                    await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() =>
                        ReignHttpTransport.PostAsync("/dialogue/respond", new JObject(), null, null, false,
                            _ => { accepted++; return Task.CompletedTask; }, client,
                            dialoguePreview: (text, _) =>
                            {
                                Require(text == "Hello.", "malformed preview reached the UI");
                                return Task.CompletedTask;
                            }));
                    Require(accepted == 0, "malformed final acknowledged");
                    wire.Expect("POST " + Alias + "/dialogue/respond");
                }
            }
            finally { ReignHttpTransport.StreamNanoDialogue = false; }
        });

        await Check("dialogue streaming deadline cancels pending delivery and keeps one dispatch", async () =>
        {
            Configure(Alias, Default);
            var body = new DialogueBody("{\"type\":\"preview\",\"seq\":1,\"text\":\"Hello.\"}\n", "");
            var preview = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var wire = new FakeWire(_ =>
            {
                var content = new StreamContent(body);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-ndjson");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });
            using var client = Client(wire);
            client.Timeout = TimeSpan.FromMilliseconds(1200);
            ReignHttpTransport.StreamNanoDialogue = true;
            try
            {
                var pending = Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() =>
                    ReignHttpTransport.PostAsync("/dialogue/respond", new JObject(), null, null, false,
                        _ => throw new Exception("late body acknowledged"), client, dialoguePreview: (text, token) =>
                        {
                            preview.TrySetResult(token);
                            return Task.Delay(Timeout.Infinite, token);
                        }));
                Require(await Task.WhenAny(pending, Task.Delay(5000)) == pending, "stream hung after deadline");
                Require((await pending).InnerException is OperationCanceledException && body.WasDisposed, "deadline or disposal missing");
                Require(preview.Task.IsCompleted && (await preview.Task).IsCancellationRequested, "queued presentation not canceled");
                wire.Expect("POST " + Alias + "/dialogue/respond");
            }
            finally { ReignHttpTransport.StreamNanoDialogue = false; }
        });

        await Check("dialogue old peers and party chat use one ordinary response", async () =>
        {
            foreach (var scenario in new[] { (Route: "/dialogue/respond", Enabled: true, OptedIn: true),
                (Route: "/dialogue/respond", Enabled: false, OptedIn: false),
                (Route: "/party-chat/respond", Enabled: true, OptedIn: false) })
            {
                Configure(Alias, Default);
                ReignHttpTransport.StreamNanoDialogue = scenario.Enabled;
                int accepted = 0;
                try
                {
                    using var wire = new FakeWire(request =>
                    {
                        Require(request.Headers.Contains("X-Reign-Nano-Stream") == scenario.Enabled, "provider setting changed");
                        Require(request.Headers.Contains("X-Reign-Dialogue-Stream") == scenario.OptedIn, "wrong negotiation");
                        return Reply(HttpStatusCode.OK, "{\"ok\":true,\"reply\":\"Buffered.\"}");
                    });
                    using var client = Client(wire);
                    var reply = await ReignHttpTransport.PostAsync(scenario.Route, new JObject(), null, null, false,
                        _ => { accepted++; return Task.CompletedTask; }, client,
                        dialoguePreview: (_, __) => throw new Exception("buffered reply was previewed"));
                    Require(accepted == 1 && (string)reply["reply"] == "Buffered.", "buffered result was lost");
                    wire.Expect("POST " + Alias + scenario.Route);
                }
                finally { ReignHttpTransport.StreamNanoDialogue = false; }
            }
        });

        await Check("dialogue final HTTP refusal never acknowledges an incomplete turn", async () =>
        {
            ReignHttpTransport.StreamNanoDialogue = true;
            try
            {
                foreach (bool framed in new[] { false, true })
                {
                    Configure(Alias, Default);
                    using var wire = new FakeWire(_ => framed
                        ? new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent(
                                "{\"type\":\"final\",\"status\":403,\"body\":{\"ok\":false,\"error\":\"refused\"}}\n",
                                System.Text.Encoding.UTF8, "application/x-ndjson")
                        }
                        : Reply(HttpStatusCode.Forbidden, "{\"ok\":false,\"error\":\"refused\"}"));
                    using var client = Client(wire);
                    var error = await Throws<InvalidOperationException>(() =>
                        ReignHttpTransport.PostAsync("/dialogue/respond", new JObject(), null, null, false,
                            _ => throw new Exception("refusal acknowledged"), client,
                            dialoguePreview: (_, __) => throw new Exception("refusal previewed")));
                    Require(error.Message.Contains("HTTP 403:") && error.Message.Contains("refused"), "wrong refusal");
                    wire.Expect("POST " + Alias + "/dialogue/respond");
                }
            }
            finally { ReignHttpTransport.StreamNanoDialogue = false; }
        });

        await Check("dialogue view replaces one provisional line and suppresses stale presentation", () =>
        {
            ReignDialogueViewProbe.Run();
            return Task.CompletedTask;
        });

        await Check("direct Save Sync mutation loses response body", async () =>
        {
            Configure(Alias, Default);
            using (var wire = new FakeWire(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new LostBody() }))
            using (var client = Client(wire))
            {
                await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() =>
                    ReignHttpTransport.PostDirectJsonAsync(client, "/save-sync/load", "{}"));
                wire.Expect("POST " + Alias + "/save-sync/load");
            }
        });

        await Check("mutating GETs, including delivery polls and mixed-mode routes", async () =>
        {
            foreach (string route in new[] { "/actions/next?limit=10", "/diplomacy/events/next?publicHistory=true&%70ublicHistory=false",
                "/political-pressure/notices", "/clan-conflicts/notices", "/negotiations/query?negotiationId=one", "/social/catalog", "/new/unaudited" })
            {
                Configure(Alias, Default);
                using (var wire = new FakeWire(request => new HttpResponseMessage(HttpStatusCode.OK) { Content = new LostBody() }))
                using (var client = Client(wire))
                {
                    await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() => ReignHttpTransport.GetJsonAsync(route, client));
                    wire.Expect("GET " + Alias + route.Split('?')[0]);
                }
            }
        });

        await Check("Spymaster partial effect followed by timeout is submitted once", async () =>
        {
            Configure(Alias, Default);
            int partialEffects = 0;
            using (var wire = new FakeWire(request => { partialEffects++; throw new TaskCanceledException("reply timed out"); }))
            using (var client = Client(wire))
            {
                await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() => Post(client, "/court/spymaster/social/apply"));
                Require(partialEffects == 1, "partial effect was repeated");
                wire.Expect("POST " + Alias + "/court/spymaster/social/apply");
            }
        });

        await Check("health connection refusal is pre-dispatch and confers no peer authority", async () =>
        {
            Configure(Alias, Default);
            using (var wire = new FakeWire(request => throw new Exception("application should never be submitted")) { RefuseHealth = true })
            using (var client = Client(wire))
            {
                var error = await Throws<HttpRequestException>(() => Post(client, "/actions/report"));
                Require(error.GetType() == typeof(HttpRequestException), "preflight refusal was called an unknown mutation");
                Require(wire.Health.Count == 1 && wire.Health[0] == Alias, "attempted an unverified peer");
                wire.Expect();
            }
        });

        await Check("safe reads keep cached and configured fallback, including POST queries", async () =>
        {
            foreach (string route in new[] { "/api/gameplay-options", "/diplomacy/events/next?publicHistory=true#ignored", "/identity/query", "/court/view" })
            {
                Configure(Alias, OtherBackend);
                using (var wire = new FakeWire(request => request.RequestUri.Port == 8099
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new LostBody() }
                    : Reply(HttpStatusCode.OK, "{\"ok\":true}")))
                using (var client = Client(wire))
                {
                    bool get = !route.StartsWith("/identity/") && !route.StartsWith("/court/");
                    JObject result = get ? await ReignHttpTransport.GetJsonAsync(route, client) :
                        route == "/court/view" ? (await ReignHttpTransport.PostDirectJsonAsync(client, route, "{}")).Json : await Post(client, route);
                    Require((bool)result["ok"], "failed to read from fallback");
                    string path = route.Split('?')[0];
                    string method = get ? "GET " : "POST ";
                    wire.Expect(method + OtherBackend + path, method + Alias + path);
                }
            }
        });

        await Check("success teaching the read cache cannot move a later mutation", async () =>
        {
            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => Reply(HttpStatusCode.OK, "{\"ok\":true}")))
            using (var client = Client(wire))
            {
                await ReignHttpTransport.GetJsonAsync("/api/gameplay-options", client);
                ReignSettings.Instance.LocalServerUrl = Default;
                await Post(client, "/actions/report");
                wire.Expect("GET " + OtherBackend + "/api/gameplay-options", "POST " + Default + "/actions/report");
            }
        });

        await Check("gossip readiness and portrait operation status stay with the configured backend", async () =>
        {
            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => Reply(HttpStatusCode.OK, "{\"ok\":true}")))
            using (var client = Client(wire))
            {
                await ReignHttpTransport.GetJsonAsync("/gossip/status?deliveryOnly=true", client);
                await Post(client, "/gossip/tick");
                ReignServerEndpoint.ReportSuccess(OtherBackend, 0);
                await Post(client, "/portraits/generate/status");
                wire.Expect("GET " + Alias + "/gossip/status", "POST " + Alias + "/gossip/tick",
                    "POST " + Alias + "/portraits/generate/status");
            }

            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => throw new HttpRequestException("status reply lost")))
            using (var client = Client(wire))
            {
                var error = await Throws<HttpRequestException>(() => Post(client, "/portraits/generate/status"));
                Require(error.GetType() == typeof(HttpRequestException), "read failure reported as an unknown mutation");
                wire.Expect("POST " + Alias + "/portraits/generate/status");
            }
        });

        await Check("a lost portrait generation reply recovers the same operation through status", async () =>
        {
            Configure(Alias, OtherBackend);
            string operationId = new string('a', 32);
            var payload = new JObject { ["generationOperationId"] = operationId };
            int generationRequests = 0;
            using (var wire = new FakeWire(request =>
            {
                var received = JObject.Parse(request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                Require((string)received["generationOperationId"] == operationId, "the operation ID changed");
                if (request.RequestUri.AbsolutePath == "/portraits/generate")
                {
                    generationRequests++;
                    throw new TaskCanceledException("provider reply timed out after server receipt");
                }
                Require(generationRequests == 1, "status ran without exactly one generation request");
                return Reply(HttpStatusCode.OK, "{\"ok\":true,\"generationStatus\":\"completed\"}");
            }))
            using (var client = Client(wire))
            {
                await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() =>
                    ReignHttpTransport.PostAsync("/portraits/generate", payload, null, null, false, null, client));
                await Throws<HttpRequestException>(() => ReignHttpTransport.PostAsync(
                    "/portraits/generate/status", payload, null, null, false, null, client));
                wire.Expect("POST " + Alias + "/portraits/generate");
                ExpireBackoff();
                JObject status = await ReignHttpTransport.PostAsync("/portraits/generate/status", payload,
                    null, null, false, null, client);
                Require((string)status["generationStatus"] == "completed", "the existing operation was not recovered");
                wire.Expect("POST " + Alias + "/portraits/generate", "POST " + Alias + "/portraits/generate/status");
            }
        });

        await Check("configured fragments cannot turn a read into a delivery request", async () =>
        {
            Configure(Alias + "/actions/next#", Default);
            using (var wire = new FakeWire(request => throw new Exception("invalid URL should never be submitted")))
            using (var client = Client(wire))
            {
                var error = await Throws<InvalidOperationException>(() => ReignHttpTransport.GetJsonAsync("/api/gameplay-options", client));
                Require(error.Message.Contains("query or fragment"), "invalid endpoint failure was unclear");
                wire.Expect();
                Require(wire.Health.Count == 0, "invalid endpoint performed a handshake");
            }
        });

        await Check("Court releases a half-open claim when endpoint validation fails", async () =>
        {
            Configure(Alias + "/actions/next#", Default);
            ReignServerEndpoint.ReportTransportFailure(0);
            ExpireBackoff();
            using (var wire = new FakeWire(request => throw new Exception("invalid URL should never be submitted")))
            using (var client = Client(wire))
            {
                await Throws<InvalidOperationException>(() =>
                    ReignHttpTransport.PostDirectJsonAsync(client, "/court/view", "{}", checkAvailability: true));
                Require(ReignServerEndpoint.TryBeginRequest(out string error, out long claim) && claim != 0,
                    "Court stranded the half-open claim: " + error);
                ReignServerEndpoint.ReleaseRequest(claim);
                wire.Expect();
            }
        });

        await Check("a successful response preserves the application error contract", async () =>
        {
            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => Reply(HttpStatusCode.Conflict, "known refusal")))
            using (var client = Client(wire))
            {
                var error = await Throws<InvalidOperationException>(() => Post(client, "/actions/report"));
                Require(error.Message == "HTTP 409: known refusal", "HTTP refusal changed");
                wire.Expect("POST " + Alias + "/actions/report");
            }
        });

        await Check("ambiguous HTTP and invalid JSON replies are observable", async () =>
        {
            foreach (var status in new[] { HttpStatusCode.TemporaryRedirect, HttpStatusCode.GatewayTimeout, HttpStatusCode.OK })
            {
                Configure(Alias, Default);
                using (var wire = new FakeWire(request => Reply(status, "invalid json")))
                using (var client = Client(wire))
                {
                    await Throws<ReignHttpTransport.UnknownMutationOutcomeException>(() => Post(client, "/actions/report"));
                    wire.Expect("POST " + Alias + "/actions/report");
                }
            }
        });

        await Check("client acceptance callback failure cannot retry even a safe read", async () =>
        {
            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => Reply(HttpStatusCode.OK, "{\"ok\":true}")))
            using (var client = Client(wire))
            {
                await Throws<HttpRequestException>(() => Post(client, "/identity/query",
                    response => throw new HttpRequestException("local acceptance failed")));
                wire.Expect("POST " + OtherBackend + "/identity/query");
            }
        });

        await Check("abandoned save owner sends no request", async () =>
        {
            Configure(Alias, OtherBackend);
            using (var wire = new FakeWire(request => Reply(HttpStatusCode.OK, "{}")))
            using (var client = Client(wire))
            {
                await Throws<OperationCanceledException>(() =>
                    ReignHttpTransport.PostAsync("/actions/report", new JObject(), () => Task.FromResult(false),
                        null, false, null, client));
                wire.Expect();
                Require(wire.Health.Count == 0, "abandoned request performed a handshake");
            }
        });

        await Check("closed game scope sends no portrait request", async () =>
        {
            Configure(Alias, OtherBackend);
            var closedScope = new ReignMainThread.GameScope { Closed = true };
            using (var wire = new FakeWire(request => Reply(HttpStatusCode.OK, "{}")))
            using (var client = Client(wire))
            {
                await Throws<OperationCanceledException>(() =>
                    ReignHttpTransport.PostAsync("/portraits/generate", new JObject(), null,
                        () => true, false, null, client, requestScope: closedScope));
                wire.Expect();
                Require(wire.Health.Count == 0, "closed game scope performed a handshake");
            }
        });
    }

    private static HttpClient Client(FakeWire wire) => new HttpClient(ReignHttpTransport.CreateProtocolPipeline(wire));

    private static Task<JObject> Post(HttpClient client, string route, Func<JObject, Task> accepted = null) =>
        ReignHttpTransport.PostAsync(route, new JObject(), null, null, false, accepted, client);

    private static void Configure(string configured, string cached)
    {
        ReignSettings.Instance.LocalServerUrl = configured;
        ReignServerEndpoint.ReportSuccess(cached, 0);
    }

    private static void ExpireBackoff()
    {
        // Expire the fixture's circuit backoff without wall-clock delay.
        typeof(ReignServerEndpoint).GetField("_unavailableUntilUtc", BindingFlags.Static | BindingFlags.NonPublic)
            .SetValue(null, DateTime.MinValue);
    }

    private static async Task<T> Throws<T>(Func<Task> act) where T : Exception
    {
        try { await act(); }
        catch (T error) { return error; }
        throw new Exception("Expected " + typeof(T).Name);
    }

    private static async Task Check(string name, Func<Task> check)
    {
        try { await check(); Console.WriteLine("PASS " + name); }
        catch (Exception error) { throw new Exception("Failed " + name, error); }
    }

    private static void Require(bool condition, string error)
    {
        if (!condition) throw new Exception(error);
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string body) =>
        new HttpResponseMessage(code) { Content = new StringContent(body) };

    private sealed class FakeWire : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _reply;
        private readonly List<string> _requests = new List<string>();
        internal readonly List<string> Health = new List<string>();
        internal bool RefuseHealth;

        internal FakeWire(Func<HttpRequestMessage, HttpResponseMessage> reply) { _reply = reply; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Uri uri = request.RequestUri;
            string origin = uri.GetLeftPart(UriPartial.Authority);
            HttpResponseMessage response;
            if (uri.AbsolutePath == "/health")
            {
                Health.Add(origin);
                if (RefuseHealth) throw new HttpRequestException("connection refused", new SocketException((int)SocketError.ConnectionRefused));
                response = Reply(HttpStatusCode.OK, "{\"service\":\"BannerlordReignServer\",\"protocolVersion\":1}");
            }
            else
            {
                Require(request.Headers.Contains("X-Reign-Protocol"), "mutation passed without the handshake header");
                _requests.Add(request.Method + " " + origin + uri.AbsolutePath);
                response = _reply(request);
            }
            response.RequestMessage = request;
            return Task.FromResult(response);
        }

        internal void Expect(params string[] expected)
        {
            Require(_requests.SequenceEqual(expected), "HTTP dispatches: " + string.Join(", ", _requests));
        }
    }

    private sealed class StalledBody : HttpContent
    {
        private readonly TaskCompletionSource<bool> gate = new TaskCompletionSource<bool>();
        internal bool Disposed;
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) => gate.Task;
        protected override bool TryComputeLength(out long length) { length = 1; return true; }
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            gate.TrySetException(new IOException("stream closed"));
            base.Dispose(disposing);
        }
    }

    private sealed class LostBody : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext context) =>
            Task.FromException(new IOException("response stream broke after headers"));
        protected override bool TryComputeLength(out long length) { length = 10; return true; }
    }

    private sealed class DialogueBody : Stream
    {
        private readonly byte[] first, final;
        private readonly TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private int position;
        internal bool WasDisposed;
        internal DialogueBody(string preview, string terminal)
        {
            first = System.Text.Encoding.UTF8.GetBytes(preview);
            final = System.Text.Encoding.UTF8.GetBytes(terminal);
        }
        internal void Release() => release.TrySetResult(true);
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (position >= first.Length && !await release.Task.ConfigureAwait(false))
                throw new IOException("response disposed");
            cancellationToken.ThrowIfCancellationRequested();
            if (count == 0 || position == first.Length + final.Length) return 0;
            buffer[offset] = position < first.Length ? first[position] : final[position - first.Length];
            position++;
            return 1;
        }
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            release.TrySetResult(false);
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

internal sealed class ReignDialogueViewProbe
{
    private sealed class ConversationRequestOwner { internal ReignChatLineVM PreviewLine { get; set; } }
    private sealed class ReignChatLineVM
    {
        internal ReignChatLineVM(string speaker, string text, string role) { Text = text; Role = role; }
        internal string Text { get; set; }
        internal string ExchangeId { get; set; }
        internal string Role { get; }
    }
    private sealed class StubHero { internal string Name => "Speaker"; }
    private readonly StubHero _hero = new StubHero();
    private readonly List<ReignChatLineVM> ChatLines = new List<ReignChatLineVM>();
    private int ChatScrollVersion;
    private ConversationRequestOwner current;
    private bool _conversationFinishRequested;

    private bool IsRequestOwnerCurrent(ConversationRequestOwner owner) => ReferenceEquals(current, owner);
    private void AddChatLine(string speaker, string text, string role, string exchangeId) =>
        ChatLines.Add(new ReignChatLineVM(speaker, text, role) { ExchangeId = exchangeId });

    // shipped-preview-view-methods

    internal static void Run()
    {
        var view = new ReignDialogueViewProbe();
        var original = view.current = new ConversationRequestOwner();
        ReignHttpTransport.StreamNanoDialogue = true;
        try
        {
            view.ShowDialoguePreview(original, "Hello.", CancellationToken.None);
            var line = view.ChatLines.Single();
            view.ShowDialoguePreview(original, "Hello. Welcome.", CancellationToken.None);
            if (view.ChatLines.Single() != line || line.Text != "Hello. Welcome." || line.Role != "npc"
                || view.ChatScrollVersion != 2) throw new Exception("wrong provisional growth or style");
            view.InsertAcceptedDialogueLine(original, "Authoritative.", "exchange");
            if (view.ChatLines.Single() != line || line.Text != "Authoritative." || line.ExchangeId != "exchange")
                throw new Exception("authoritative replacement duplicated or retained provisional text");

            var next = view.current = new ConversationRequestOwner();
            view.ShowDialoguePreview(original, "Old load.", CancellationToken.None);
            view.ShowDialoguePreview(next, "Late.", new CancellationToken(true));
            view._conversationFinishRequested = true;
            view.ShowDialoguePreview(next, "Closed.", CancellationToken.None);
            if (view.ChatLines.Count != 1) throw new Exception("canceled, stale or closed preview displayed");
            view._conversationFinishRequested = false;
            view.ShowDialoguePreview(next, "Remove on failure.", CancellationToken.None);
            view.ClearDialoguePreview(original);
            if (view.ChatLines.Count != 2) throw new Exception("old owner cleared current preview");
            view.ClearDialoguePreview(next);
            if (view.ChatLines.Single() != line) throw new Exception("failed preview was retained");
            view.InsertAcceptedDialogueLine(next, "Legacy JSON.", "legacy");
            if (view.ChatLines.Count != 2 || view.ChatLines.Last().Text != "Legacy JSON.")
                throw new Exception("buffered final failed to insert");
        }
        finally { ReignHttpTransport.StreamNanoDialogue = false; }
    }
}
'@

# Compile the shipped transport, endpoint, JSON writer and handshake together.
# Supply fixture implementations only for game-owned dependencies.
$probeFile = Join-Path ([IO.Path]::GetTempPath()) ('ReignClientTransport-' + [Guid]::NewGuid().ToString('N') + '.cs')
try {
    $view = Get-Content -LiteralPath (Join-Path $Workspace 'Reign/src/Modules/Dialogue/UI/ViewModels/ReignIndividualChatScreenVM.cs') -Raw
    $start = $view.IndexOf('private void ShowDialoguePreview(', [StringComparison]::Ordinal)
    $end = $view.IndexOf('// Bannerlord thread, immediately after inserting the accepted reply.Text', [StringComparison]::Ordinal)
    if ($start -lt 0 -or $end -le $start) { throw 'Missing shipped Individual Chat preview methods.' }
    $probe = $probe.Replace('// shipped-preview-view-methods', $view.Substring($start, $end - $start))
    [IO.File]::WriteAllText($probeFile, $probe)
    $sources = @($probeFile, (Join-Path $integration 'ReignHttpTransport.cs'),
        (Join-Path $integration 'ReignDialogueStreamReader.cs'),
        (Join-Path $Workspace 'Reign/src/Modules/Dialogue/Integration/ReignSpeech.cs'),
        (Join-Path $integration 'ReignServerEndpoint.cs'), (Join-Path $integration 'ReignJsonHttpContent.cs'),
        (Join-Path $contracts 'ReignProtocolHandler.cs'))
    $references = @((Get-ChildItem -LiteralPath (Join-Path $PSHOME 'ref') -Filter '*.dll').FullName)
    $references += [Newtonsoft.Json.Linq.JObject].Assembly.Location
    Add-Type -Path $sources -ReferencedAssemblies $references -CompilerOptions '/nullable:annotations','/nowarn:CS0618,CS1701,SYSLIB0014'
    $null = [ReignClientTransportProbe]::Run().GetAwaiter().GetResult()
}
finally {
    Remove-Item -LiteralPath $probeFile -ErrorAction SilentlyContinue
}
