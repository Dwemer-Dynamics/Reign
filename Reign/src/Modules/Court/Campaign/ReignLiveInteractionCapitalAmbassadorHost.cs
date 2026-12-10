#if !REIGN_EXCLUDE_COURT
using System;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Court;
using Reign.Client.Court.Campaign;
using Reign.Client.Court.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.WorldSimulation.Campaign
{
    public static partial class ReignLiveInteractionTestHost
    {
        private static async Task<LiveCommandResult> ExecuteCapitalAmbassadorTestAsync(JObject command)
        {
            ReignCourtCampaignBehavior court = ReignServices.Court;
            if (court == null) return LiveCommandResult.Failed("The production court controller is unavailable.");
            string runId = command.Value<string>("fixtureRunId") ?? command.Value<string>("runId") ?? Guid.NewGuid().ToString("N");
            string phase = (command.Value<string>("phase") ?? command.Value<string>("profile") ?? command.Value<string>("text") ?? "preflight").Trim().ToLowerInvariant();
            JObject result;
            try
            {
                if (phase == "prepare")
                    result = await ReignCourtTestControls.PrepareCapitalAmbassadorFixtureAsync(court, runId, command).ConfigureAwait(false);
                else if (phase == "server_matrix")
                {
                    ReignCourtServerResponse response = await ReignCourtServerClient.RunCapitalAmbassadorServerMatrixAsync(runId).ConfigureAwait(false);
                    result = response.Raw ?? new JObject();
                    if (result.Property("ok") == null) result["ok"] = response.Ok;
                    if (!response.Ok && result.Property("error") == null) result["error"] = response.Error;
                }
                else
                    result = await ReignMainThread.InvokeAsync(() => ReignCourtTestControls.RunCapitalAmbassadorTestProfile(court, runId, phase, command)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                result = new JObject
                {
                    ["ok"] = false,
                    ["runId"] = runId,
                    ["profile"] = "capital_ambassador",
                    ["phase"] = phase,
                    ["error"] = ex.Message
                };
            }
            return result.Value<bool?>("ok") == true
                ? LiveCommandResult.Completed("The capital/ambassador acceptance phase completed.", result)
                : LiveCommandResult.Failed("The capital/ambassador acceptance phase did not meet its gate.", result);
        }
    }
}
#endif
