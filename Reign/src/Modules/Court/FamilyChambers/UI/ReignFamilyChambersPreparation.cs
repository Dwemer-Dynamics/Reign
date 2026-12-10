using System;
using System.Threading.Tasks;
using Reign.Client.Court;
using Reign.Client.UI.EventArt;
using Reign.Client.Court.Integration;
using Reign.Client.Court.UI;
using Reign.Client.Dialogue.UI;
using Reign.Client.Platform.Integration;

namespace Reign.Client.Court.FamilyChambers
{
    internal static class ReignFamilyChambersPreparation
    {
        internal static async void Begin(FamilyChambersSessionRecord session)
        {
            if (session?.ChatRecord == null) return;
            try
            {
                await ReignScenePreparationCoordinator.RunAsync(session.ChatRecord,
                    () => { ReignPartyChatScreenManager.OpenCastle(session.ChatRecord); return Task.CompletedTask; },
                    () => ReignCastleSceneClient.PrepareFamilyAsync(session)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                session.ChatRecord.ImageStatus = "failed";
                ReignLog.Warn("Family Chambers scene preparation failed; continuing without generated art: " + ex.Message);
            }
        }
    }
}
