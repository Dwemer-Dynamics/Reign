using System;
using System.Collections.Generic;
using System.Linq;
using Reign.Core.Contracts.Actions;
using Reign.Client.UI.ViewModels;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Engine.GauntletUI;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;
using Reign.Client.Platform.Integration;
using Reign.Client.Actions;
using Reign.Client.Characters.UI;
using Reign.Client.Platform.Runtime;
using Reign.Client.Platform.Settings;
using Reign.Client.WorldSimulation.UI;

namespace Reign.Client.Dialogue.UI
{
    public interface IReignActionHost
    {
        IReadOnlyList<Hero> ActionParticipants { get; }
        bool ActionBusy { get; }
        ReignActionComposerVM Composer { get; }
    }

    public interface IReignTavernActionHost : IReignActionHost
    {
        TavernHouseActionContext TavernActionContext { get; }
    }

    public static class ReignActionBuilder
    {
        private static ScreenBase _screen;
        private static GauntletLayer _layer;
        private static ScreenLayer _previousFocus;
        private static IReignActionHost _owner;
        private static ReignActionBuilderVM _vm;
        private static ScreenBase _requestedScreen;
        private static IReignActionHost _requestedOwner;
        public static bool IsOpen => _layer != null;
        public static bool IsCalibrationFixture { get; private set; }

        public static bool Handle(ScreenBase screen, IReignActionHost owner)
        {
            if (IsOpen) return true;
            if (owner == null || owner.ActionBusy || screen == null || screen != ScreenManager.TopScreen) return false;
            if (!(Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt))) return false;
            if (Input.IsKeyReleased(InputKey.D)) return TryOpenForHost(screen, owner, developer: true);
            return Input.IsKeyReleased(InputKey.A) && TryOpenForHost(screen, owner);
        }

        internal static bool RequestOpenForHost(ScreenBase screen, IReignActionHost owner)
        {
            if (IsOpen || owner == null || owner.ActionBusy || screen == null || screen != ScreenManager.TopScreen) return false;
            _requestedScreen = screen;
            _requestedOwner = owner;
            return true;
        }

        internal static bool TryOpenForHost(ScreenBase screen, IReignActionHost owner, bool developer = false)
        {
            if (IsOpen || owner == null || owner.ActionBusy || screen == null || screen != ScreenManager.TopScreen) return false;
            var participants = owner.ActionParticipants.Where(h => h != null && !h.IsDead && !h.IsChild && h != Hero.MainHero).ToList();
            if (participants.Count == 0) return false;
            if (!developer && !Dialogue.UI.ReignActionEditableTextWidget.IsNativeTextCompatible)
                throw new InvalidOperationException("The native text editor is incompatible with protected Reign action sentences.");
            bool correspondence = owner is ReignCorrespondenceScreenVM;
#if !REIGN_EXCLUDE_COURT
            correspondence |= owner is Reign.Client.Court.UI.ReignWarCouncilScreenVM;
#endif
            var channel = correspondence ? AgreementChannel.Correspondence : AgreementChannel.InPerson;
            var campaign = TaleWorlds.CampaignSystem.Campaign.Current;
            var agreements = ReignServices.Agreement;
            Func<ReignSightingPicker.Person, bool> insertSighting = null;
            if (!developer && CanAskSighting(owner))
            {
                insertSighting = person =>
                {
                    if (owner.ActionBusy || screen != ScreenManager.TopScreen || _owner != owner
                        || campaign != TaleWorlds.CampaignSystem.Campaign.Current || !CanAskSighting(owner)
                        || !owner.ActionParticipants.Any())
                        return false;
                    Hero hero = Hero.Find(person.Id);
                    if (!ReignActionBuilderVM.CanPickLord(hero) || hero.Name.ToString() != person.Name) return false;
                    return owner.Composer.TryInsertSighting(hero.StringId, ReignActionBuilderVM.SightingQuestion(person.Name));
                };
            }
            _owner = owner;
            Open(screen, new ReignActionBuilderVM(participants, a =>
            {
                if (developer)
                {
                    if (owner.ActionBusy || screen != ScreenManager.TopScreen || _owner != owner
                        || campaign != TaleWorlds.CampaignSystem.Campaign.Current || agreements != ReignServices.Agreement)
                        throw new InvalidOperationException("This conversation is no longer ready for a Dev Mode action.");
                    var participant = owner.ActionParticipants.FirstOrDefault(h =>
                        h != null && !h.IsDead && !h.IsChild && h != Hero.MainHero && h.StringId == a.NpcId);
                    if (participant == null)
                        throw new InvalidOperationException("The selected person is no longer in this conversation.");
                    if (TavernHouseVisitAction.Contains(a) && owner is ReignTavernHouseScreenVM tavern)
                    {
                        tavern.ExecuteDeveloperVisit(ReignActionService.PrepareDeveloper(a, channel, participant.StringId));
                        Close();
                        return;
                    }
                    var receipt = ReignActionService.RunDeveloper(a, channel, participant, owner is ReignPartyChatScreenVM);
                    InformationManager.DisplayMessage(new InformationMessage(receipt.Message));
                }
                else if (a.NpcAcceptedHash == a.TermsHash()
                    && a.Clauses.Any(clause => ReignRulerRecruitment.IsAction(clause.ActionId)))
                {
                    try
                    {
                        if (owner.ActionBusy || screen != ScreenManager.TopScreen || _owner != owner || channel != AgreementChannel.InPerson
                            || campaign != TaleWorlds.CampaignSystem.Campaign.Current || agreements != ReignServices.Agreement)
                            throw new InvalidOperationException("This audience has ended.");
                        agreements.PrepareOffer(a, a.PlayerId, a.NpcId, a.ConversationId, out var receipt, channel);
                        if (receipt != null) InformationManager.DisplayMessage(new InformationMessage(receipt.Message));
                    }
                    catch (InvalidOperationException ex)
                    {
                        InformationManager.DisplayMessage(new InformationMessage(ex.Message));
                        return;
                    }
                }
                else owner.Composer.Insert(a);
                Close();
            }, Close, developer ? null : owner.Composer.State.Draft, correspondence,
                (owner as ReignSocialEventScreenVM)?.ActiveWeddingId ?? "", (owner as IReignTavernActionHost)?.TavernActionContext,
                developer, insertSighting));
            return true;
        }

        private static bool CanAskSighting(IReignActionHost owner) => ReignSettings.Instance?.McmTestModeEnabled != true
            && (owner is ReignIndividualChatScreenVM individual && individual.CanPickSighting
                || owner is ReignPartyChatScreenVM party && party.CanPickSighting
                || owner is ReignSocialEventScreenVM social && social.CanPickSighting
                || owner is ReignTavernHouseScreenVM);

        public static void OpenForCalibration(Hero hero)
        {
            if (hero == null || Hero.MainHero == null) throw new InvalidOperationException("A campaign character is required.");
            Close();
            IsCalibrationFixture = true;
            // Accept closes a temporary draft only; no host, provider or executor exists.
            Open(ScreenManager.TopScreen, new ReignActionBuilderVM(new[] { hero }, _ => Close(), Close));
        }

        internal static bool OpenWeddingTownPicker(string couple, List<Settlement> towns, Action<Settlement> select, Action closed)
        {
            var screen = ScreenManager.TopScreen;
            if (IsOpen || screen == null) return false;
            var vm = new ReignActionBuilderVM(Array.Empty<Hero>(), _ => Close(), Close);
            vm.UseWeddingTownPicker(couple, towns, town => { Close(); select(town); }, closed);
            Open(screen, vm);
            return true;
        }

        private static void Open(ScreenBase screen, ReignActionBuilderVM vm)
        {
            _screen = screen; _vm = vm; _previousFocus = ScreenManager.FocusedLayer;
            try
            {
                _layer = new GauntletLayer("ReignActionBuilder", 10020, true);
                _layer.LoadMovie("ReignActionBuilder", _vm);
                _layer.Input.IsKeysAllowed = true;
                _layer.Input.IsMouseButtonAllowed = true;
                _layer.Input.IsMouseWheelAllowed = true;
                _layer.IsFocusLayer = true; _layer.ActiveCursor = CursorType.Default;
                _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
                screen.AddLayer(_layer); screen.MouseVisible = true; ScreenManager.TrySetFocus(_layer);
            }
            catch { Close(); throw; }
        }

        public static void ApplicationTick()
        {
            if (_requestedOwner != null)
            {
                var owner = _requestedOwner;
                var screen = _requestedScreen;
                _requestedOwner = null;
                _requestedScreen = null;
                if (!IsOpen)
                {
                    try
                    {
                        if (TryOpenForHost(screen, owner))
                            ReignLog.Info("Opened action sentences from a native control.");
                    }
                    catch (Exception ex)
                    {
                        Close();
                        ReignLog.Exception("Opening action sentences", ex);
                        InformationManager.DisplayMessage(new InformationMessage("Action sentences could not be opened."));
                    }
                }
            }
            if (!IsOpen) return;
            if (_screen != ScreenManager.TopScreen) { Close(); return; }
            _layer.InputRestrictions.SetInputRestrictions(true, InputUsageMask.All);
            ScreenManager.TrySetFocus(_layer);
            if (Input.IsKeyReleased(InputKey.Escape) || _layer.Input.IsKeyReleased(InputKey.Escape)) { _vm.ExecuteCancel(); return; }
            if (Input.IsKeyReleased(InputKey.Enter) || _layer.Input.IsKeyReleased(InputKey.Enter))
            { if (_vm.EntryVisible) _vm.ExecuteNext(); else if (_vm.CanAccept) _vm.ExecuteAccept(); }
        }

        public static void CloseFor(IReignActionHost owner)
        {
            if (_requestedOwner == owner)
            {
                _requestedOwner = null;
                _requestedScreen = null;
            }
            if (_owner == owner) Close();
        }

        public static void Close()
        {
            if (_layer != null)
            {
                _layer.IsFocusLayer = false; _layer.InputRestrictions.ResetInputRestrictions(); ScreenManager.TryLoseFocus(_layer);
                if (_screen?.HasLayer(_layer) == true) _screen.RemoveLayer(_layer);
            }
            _vm?.OnFinalize(); _vm = null; _layer = null; _owner = null; _screen = null;
            IsCalibrationFixture = false;
            if (_previousFocus != null) ScreenManager.TrySetFocus(_previousFocus);
            _previousFocus = null;
        }
    }
}
