using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Reign.Client.UI;
using TaleWorlds.CampaignSystem;
using NativeCampaign = TaleWorlds.CampaignSystem.Campaign;
using Reign.Client.Dialogue.Runtime;
using Reign.Client.Dialogue.UI;
using Reign.Client.Persistence.Save;
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Dialogue.Campaign
{
    public sealed class ReignPartyChatHistoryBehavior : CampaignBehaviorBase
    {
        public static ReignPartyChatHistoryBehavior Instance => ReignServices.PartyChatHistory;
        private NativeCampaign _owner;
        public int Epoch { get; private set; }
        internal ReignPartyChatContinuation Last { get; private set; }
        public override void RegisterEvents() { _owner = NativeCampaign.Current; ReignServices.PartyChatHistory = this; }
        internal bool Owns(int epoch) => Instance == this && _owner == NativeCampaign.Current && Epoch == epoch;
        internal void Store(ReignPartyChatContinuation snapshot, int epoch)
        {
            if (Owns(epoch)) Last = snapshot;
        }
        internal void EndCampaign() { Epoch++; Last = null; if (Instance == this) ReignServices.PartyChatHistory = null; }

        public override void SyncData(IDataStore store)
        {
            if (store.IsSaving) ReignPartyChatScreenManager.ActiveViewModel?.PersistPartyChat();
            List<string> chunks = store.IsSaving && Last != null
                ? ReignSavePayloadCodec.Encode(JsonConvert.SerializeObject(Last)) : null;
            store.SyncData("_reign_party_chat_continuation_v1", ref chunks);
            if (!store.IsLoading) return;
            Epoch++;
            Last = null;
            if (chunks == null || chunks.Count == 0) return; // Pre-feature saves remain compatible.
            Last = JsonConvert.DeserializeObject<ReignPartyChatContinuation>(ReignSavePayloadCodec.Decode(chunks))
                ?? throw new InvalidOperationException("Saved party chat could not be restored.");
        }
    }
}
