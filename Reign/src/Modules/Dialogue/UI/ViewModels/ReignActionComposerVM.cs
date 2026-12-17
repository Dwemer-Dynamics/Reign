using System;
using System.Collections.Generic;
using Reign.Core.Contracts.Actions;

namespace Reign.Client.Dialogue.UI
{
    // The widget receives only this opaque, local UI identity. Executable terms never
    // come from an editable string, pasted markup, or a widget-supplied agreement.
    public sealed class ReignActionComposerVM : IDisposable
    {
        private static readonly Dictionary<string, WeakReference<ReignActionComposerVM>> Instances = new Dictionary<string, WeakReference<ReignActionComposerVM>>();
        private readonly Action _changed;
        private ReignSightingDraft _sighting;
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public ActionComposer State { get; } = new ActionComposer();
        public ReignActionComposerVM(Action changed) { _changed = changed; Instances[Id] = new WeakReference<ReignActionComposerVM>(this); }
        public static ReignActionComposerVM Find(string id) => id != null && Instances.TryGetValue(id, out var weak) && weak.TryGetTarget(out var vm) ? vm : null;
        public void SetText(string value)
        {
            if (State.Text == (value ?? "")) return;
            _sighting = null;
            State.SetText(value);
            _changed();
        }
        public void Insert(ActionAgreement draft) { State.Insert(draft); _sighting = null; _changed(); }
        public void Replace(int start, int length, string value)
        {
            string previous = State.Text;
            State.Replace(start, length, value);
            if (State.Text != previous) _sighting = null;
            _changed();
        }

        internal bool TryInsertSighting(string subjectId, string sentence)
        {
            if (!string.IsNullOrWhiteSpace(State.Text) || State.HasValidAttachment) return false;
            State.SetText(sentence);
            _sighting = new ReignSightingDraft(subjectId, sentence, TaleWorlds.CampaignSystem.Campaign.Current);
            _changed();
            return true;
        }

        internal bool TryCaptureSighting(string text, out string subjectId)
        {
            subjectId = null;
            return _sighting == null || _sighting.TryCapture(text, TaleWorlds.CampaignSystem.Campaign.Current, out subjectId);
        }

        public void Dispose() { _sighting = null; Instances.Remove(Id); }
    }
}
