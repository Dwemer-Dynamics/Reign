using Reign.Client.World;
using Reign.Client.Government.Campaign;
using Reign.Client.WorldSimulation.World;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Government.Integration
{
    public static class ReignGovernmentActionGate
    {
        public static bool TryAuthorize(ReignWorldActionRecord action, out ReignActionResult blockedResult)
        {
            blockedResult = null;
            ReignGovernmentCampaignBehavior government = ReignServices.Government;
            if (government == null || action == null) return true;
            return government.TryAuthorizeAction(action, out blockedResult);
        }
    }
}
