using System;
using TaleWorlds.GauntletUI;
using TaleWorlds.GauntletUI.BaseTypes;

namespace Reign.Client.UI.Widgets
{
    public class ReignAutoScrollPanel : ScrollablePanel
    {
        // Bannerlord may report a full platform wheel delta (for example 120)
        // rather than a normalized notch. Apply exactly one small text-line
        // step per callback so chat can be positioned precisely.
        private const float MouseWheelStep = 18f;
        private const int ScrollLayoutFrames = 4;
        private int _chatOpenVersion;
        private int _chatScrollVersion;
        private int _pendingOpenFrames = ScrollLayoutFrames;
        private int _pendingScrollFrames;

        public ReignAutoScrollPanel(UIContext context) : base(context)
        {
        }

        protected override void OnMouseScroll()
        {
            if (VerticalScrollbar == null)
            {
                base.OnMouseScroll();
                return;
            }

            float rawDelta = Context.EventManager.DeltaMouseScroll;
            if (Math.Abs(rawDelta) < float.Epsilon) return;
            if (HasOverflow) CancelPendingScroll();
            float current = VerticalScrollbar.ValueFloat;
            float direction = rawDelta > 0f ? 1f : -1f;
            float target = Math.Max(0f,
                Math.Min(VerticalScrollbar.MaxValue,
                    current - direction * MouseWheelStep));
            VerticalScrollbar.ValueFloat = target;
            SetVerticalScrollTarget(target, 0f);
        }

        // A reused viewport can receive a different conversation or restored history.
        public int ChatOpenVersion
        {
            get => _chatOpenVersion;
            set
            {
                if (value == _chatOpenVersion) return;
                _chatOpenVersion = value;
                _pendingOpenFrames = ScrollLayoutFrames;
            }
        }

        public int ChatScrollVersion
        {
            get { return _chatScrollVersion; }
            set
            {
                if (value != _chatScrollVersion)
                {
                    _chatScrollVersion = value;
                    // Preserve a reader's position when an image finishes or another
                    // message arrives; follow only a viewport already at the bottom.
                    _pendingScrollFrames = VerticalScrollbar == null
                        || VerticalScrollbar.MaxValue - VerticalScrollbar.ValueFloat <= MouseWheelStep ? ScrollLayoutFrames : 0;
                }
            }
        }

        protected override void OnLateUpdate(float dt)
        {
            base.OnLateUpdate(dt);

            if (VerticalScrollbar == null || !IsVisible || !IsRecursivelyVisible()
                || (_pendingOpenFrames == 0 && _pendingScrollFrames == 0)) return;
            bool hasOverflow = HasOverflow;
            if (hasOverflow && (VerticalScrollbar.IsPressed || VerticalScrollbar.Handle?.IsPressed == true))
            {
                CancelPendingScroll();
                return;
            }

            // Layout may be empty or hidden until history arrives. Start the
            // opening pass when the native panel has measured a scrollable range.
            bool opening = _pendingOpenFrames > 0 && hasOverflow;
            if (!opening && _pendingScrollFrames == 0) return;
            if (opening) _pendingOpenFrames--;
            if (_pendingScrollFrames > 0) _pendingScrollFrames--;

            float maxValue = VerticalScrollbar.MaxValue;
            ResetTweenSpeed();
            VerticalScrollbar.ValueFloat = maxValue;
            SetVerticalScrollTarget(maxValue, 0f);
        }

        private bool HasOverflow => VerticalScrollbar.MaxValue > 0f
            && ClipRect != null && ClipRect.Size.Y > 0f
            && InnerPanel != null && InnerPanel.Size.Y > ClipRect.Size.Y;

        private void CancelPendingScroll()
        {
            _pendingOpenFrames = 0;
            _pendingScrollFrames = 0;
        }
    }

}
