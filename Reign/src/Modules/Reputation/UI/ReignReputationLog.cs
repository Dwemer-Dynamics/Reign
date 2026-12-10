using System;
using Reign.Client.Dialogue.UI;
using Reign.Client.Platform.Integration;
using TaleWorlds.Core;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.ScreenSystem;

namespace Reign.Client.Reputation.UI
{
    internal static class ReignReputationLog
    {
        private static ScreenBase _host;
        private static GauntletLayer _layer;
        private static GauntletMovieIdentifier _movie;
        private static ReignReputationLogVM _view;
        private static bool _closeRequested;
        private static Action _releaseState;
        private static readonly object DisableOwner = new object();
        internal static bool FixtureOpen { get; private set; }

        internal static void Tick()
        {
            if (_layer == null)
            {
                if (ReignMapBarInputSafetyPatch.IsCampaignShortcutPressed(InputKey.L) && CanHandleCampaignShortcut())
                {
                    ReignMapBarInputSafetyPatch.ClaimCampaignShortcutPress(InputKey.L);
                    Open(null);
                }
                return;
            }
            if (_closeRequested || _host != ScreenManager.TopScreen || !_host.HasLayer(_layer) ||
                !_view.Current() || Input.IsKeyReleased(InputKey.Escape) || _layer.Input.IsKeyReleased(InputKey.Escape))
            {
                Close();
                return;
            }
            if (ReignMapBarInputSafetyPatch.IsCampaignShortcutPressed(InputKey.L) && CanHandleCampaignShortcut())
            {
                ReignMapBarInputSafetyPatch.ClaimCampaignShortcutPress(InputKey.L);
                Close();
            }
        }

        internal static bool CanHandleCampaignShortcut() => _layer == null
            ? ReignPartyChatScreenManager.CanUseCampaignShortcut()
            : !_closeRequested && _host == ScreenManager.TopScreen && _host.HasLayer(_layer) && _view.Current()
                && ScreenManager.FocusedLayer == _layer && ReignPartyChatScreenManager.CanUseCampaignShortcut(_layer);

        internal static void Open(string fixture)
        {
            if (_layer != null || ScreenManager.TopScreen == null) return;
            try
            {
                _host = ScreenManager.TopScreen;
                FixtureOpen = fixture != null;
                _view = new ReignReputationLogVM(() => _closeRequested = true, fixture);
                _layer = new GauntletLayer("ReignReputationLog",9999,true);
                _movie = _layer.LoadMovie("ReignReputationLog",_view);
                _layer.IsFocusLayer = true;
                _layer.InputRestrictions.SetInputRestrictions();
                _host.AddLayer(_layer);
                ScreenManager.TrySetFocus(_layer);
                var manager = Game.Current?.GameStateManager;
                if (manager != null)
                {
                    manager.RegisterActiveStateDisableRequest(DisableOwner);
                    _releaseState = () => manager.UnregisterActiveStateDisableRequest(DisableOwner);
                }
                _view.ExecuteRefresh();
            }
            catch (Exception ex)
            {
                ReignLog.Warn("Opening the reputation log failed: " + ex.Message);
                Close();
            }
        }

        internal static bool CloseFixture()
        {
            if (!FixtureOpen) return false;
            Close();
            return true;
        }

        private static void Close()
        {
            _view?.OnFinalize();
            try
            {
                if (_layer != null)
                {
                    _layer.IsFocusLayer = false;
                    _layer.InputRestrictions.ResetInputRestrictions();
                    ScreenManager.TryLoseFocus(_layer);
                    if (_movie != null) _layer.ReleaseMovie(_movie);
                }
            }
            finally
            {
                try { if (_host != null && _layer != null && _host.HasLayer(_layer)) _host.RemoveLayer(_layer); }
                finally
                {
                    _releaseState?.Invoke();
                    _releaseState = null;
                    _closeRequested = FixtureOpen = false;
                    _movie = null; _layer = null; _view = null; _host = null;
                }
            }
        }
    }
}
