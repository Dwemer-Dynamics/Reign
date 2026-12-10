using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Reign.Client.Characters.Integration;
using Reign.Client.Platform.Integration;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace Reign.Client.Reputation.UI
{
    public sealed class ReignReputationLogVM : ViewModel
    {
        private readonly Action _close;
        private readonly string _fixture;
        private readonly string _campaign;
        private readonly string _timeline;
        private readonly ReignServerClient.RequestFence _fence;
        private readonly ReignMainThread.GameScope _scope;
        private bool _closed;
        private bool _fetching;

        internal ReignReputationLogVM(Action close, string fixture)
        {
            _close = close;
            _fixture = fixture;
            _campaign = ReignCampaignIdentity.CurrentCampaignId();
            _timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            _fence = ReignServerClient.RequestFence.Capture();
            _scope = ReignMainThread.CurrentGameScope;
            Positive = new ReignReputationPageVM("positive",Navigate);
            Negative = new ReignReputationPageVM("negative",Navigate);
            OpenPages.Add(Positive);
            OpenPages.Add(Negative);
        }

        [DataSourceProperty] public ReignReputationPageVM Positive { get; }
        [DataSourceProperty] public ReignReputationPageVM Negative { get; }
        [DataSourceProperty] public MBBindingList<ReignReputationPageVM> OpenPages { get; } = new MBBindingList<ReignReputationPageVM>();
        internal bool Current() => !_closed && (_fixture != null || _fence.IsCurrentActionPoll());
        public void ExecuteClose() => _close();
        public void ExecuteRefresh() => Navigate("both","",0);

        public override void OnFinalize()
        {
            _closed = true;
            Positive.Entries.Clear();
            Negative.Entries.Clear();
            base.OnFinalize();
        }

        private void Navigate(string side, string before, int direction)
        {
            if (_fetching || !Current()) return;
            _fetching = true;
            foreach (var page in Pages(side)) page.Loading();
            if (_fixture != null)
            {
                foreach (var page in Pages(side)) page.LoadFixture(_fixture,before,direction);
                _fetching = false;
                return;
            }
            var payload = new JObject { ["campaignId"]=_campaign, ["timelineId"]=_timeline,
                ["restoreGeneration"]=_fence.SharedActivityGeneration, ["side"]=side, ["before"]=before, ["pageSize"]=8 };
            _ = FetchAsync(payload,side,before,direction);
        }

        private IEnumerable<ReignReputationPageVM> Pages(string side)
        {
            if (side != "negative") yield return Positive;
            if (side != "positive") yield return Negative;
        }

        private async Task FetchAsync(JObject payload, string side, string before, int direction)
        {
            JObject answer = null;
            try
            {
                answer = await ReignServerClient.PostOwnedJsonAsync("/reputation/player-log",payload,Current,_scope).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_closed) { return; }
            catch (Exception ex) { ReignLog.Warn("Reading the reputation log failed: " + ex.Message); }
            await ReignMainThread.InvokeAsync(() =>
                {
                    if (!Current()) return;
                    _fetching = false;
                    bool valid = (bool?)answer?["ok"] == true && (string)answer["schema"] == "reign-player-reputation-log-v1" &&
                        (string)answer["campaignId"] == _campaign && (string)answer["timelineId"] == _timeline &&
                        (string)answer["restoreGeneration"] == _fence.SharedActivityGeneration;
                    foreach (var page in Pages(side))
                    {
                        if (valid && answer[page.Side] is JObject data && data["entries"] is JArray)
                            page.Apply(data,before,direction);
                        else page.Unavailable((string)answer?["error"]);
                    }
                }).ConfigureAwait(false);
        }
    }

    public sealed class ReignReputationPageVM : ViewModel
    {
        private readonly Action<string,string,int> _navigate;
        private readonly List<string> _previous = new List<string>();
        private string _current = "", _next = "", _status = "";
        private bool _loaded;
        internal string Side { get; }
        internal ReignReputationPageVM(string side, Action<string,string,int> navigate) { Side=side; _navigate=navigate; }
        [DataSourceProperty] public MBBindingList<ReignReputationEntryVM> Entries { get; } = new MBBindingList<ReignReputationEntryVM>();
        [DataSourceProperty] public int EntryCount => Entries.Count;
        [DataSourceProperty] public bool CanGoNewer => _previous.Count>0;
        [DataSourceProperty] public bool CanGoOlder => _next.Length>0;
        [DataSourceProperty] public string Status => _status;
        [DataSourceProperty] public string Detail { get; private set; } = "";
        [DataSourceProperty] public bool ShowsDetail => Detail.Length>0;
        [DataSourceProperty] public bool ShowsEntries => !ShowsDetail;

        public void ExecuteOlder() { if (CanGoOlder) _navigate(Side,_next,1); }
        public void ExecuteNewer() { if (CanGoNewer) _navigate(Side,_previous[_previous.Count-1],-1); }
        public void ExecuteRefresh() => _navigate(Side,"",0);
        public void ExecuteBack() => ShowDetail("");
        private void ShowDetail(string detail)
        {
            Detail = detail;
            OnPropertyChanged(nameof(Detail)); OnPropertyChanged(nameof(ShowsDetail)); OnPropertyChanged(nameof(ShowsEntries));
        }
        private void SetStatus(string text) { _status=text; OnPropertyChanged(nameof(Status)); }
        internal void Loading() => SetStatus("Reading the log…");
        internal void Unavailable(string reason) => SetStatus(_loaded ? "Showing the last reading. Refresh to try again." :
            string.IsNullOrWhiteSpace(reason) ? "The log is unavailable. Refresh to try again." : reason);

        internal void Apply(JObject data,string cursor,int direction)
        {
            if (direction>0) _previous.Add(_current);
            else if (direction<0) _previous.RemoveAt(_previous.Count-1);
            else _previous.Clear();
            _current=cursor; _next=(string)data["next"] ?? ""; _loaded=true;
            ExecuteBack();
            Entries.Clear();
            OnPropertyChanged(nameof(EntryCount));
            foreach (var row in ((JArray)data["entries"]).OfType<JObject>())
                Entries.Add(new ReignReputationEntryVM(row,ShowDetail));
            OnPropertyChanged(nameof(EntryCount)); OnPropertyChanged(nameof(CanGoNewer)); OnPropertyChanged(nameof(CanGoOlder));
            SetStatus(Entries.Count==0 ? (Side=="positive" ? "No favorable accounts have reached you." : "No adverse accounts have reached you.") : "");
        }

        internal void LoadFixture(string variant,string before,int direction)
        {
            if (variant=="unavailable") { Unavailable(null); return; }
            var entries=new JArray();
            bool positive=Side=="positive";
            int first=(positive?480:340)-(before.Length>0?8:0);
            if (variant!="empty") for (int i=0;i<8;i++)
            {
                string summary=positive ? "Caravan hands remember you sharing your winter stores outside Lycaron." :
                    "An accusation about the missing toll has reached your household.";
                entries.Add(new JObject { ["number"]=first-i, ["knownDay"]=80-i, ["evidence"]= !positive && i==1 ? "Corrected" :
                    positive ? "Your deed" : "Heard report", ["reach"]="Reach unknown", ["description"]=summary });
            }
            Apply(new JObject { ["entries"]=entries, ["next"]=entries.Count>0 && before.Length==0 ? (first-7).ToString() : "" },before,direction);
        }
    }

    public sealed class ReignReputationEntryVM : ViewModel
    {
        private readonly Action<string> _read;
        private readonly string _full;
        [DataSourceProperty] public string Heading { get; }
        [DataSourceProperty] public string Description { get; }
        [DataSourceProperty] public string Provenance { get; }
        internal ReignReputationEntryVM(JObject row, Action<string> read)
        {
            _read=read;
            double day=(double?)row["knownDay"] ?? 0;
            Heading="#" + (string)row["number"] + "   ·   " + CampaignTime.Days((float)day).ToString();
            string summary=(string)row["description"] ?? "";
            Description=summary;
            if (summary.Length>108)
            {
                int split=summary.LastIndexOf(' ',107);
                Description=summary.Substring(0,split>65 ? split : 107).TrimEnd() + "…";
            }
            Provenance=(string)row["evidence"] + "   ·   " + (string)row["reach"];
            _full=Heading + "\n\n" + summary + "\n\n" + Provenance;
        }
        public void ExecuteRead() => _read(_full);
    }
}
