using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Reign.Core.Contracts.Actions;
using Reign.Shared.Rulers;
using Reign.Shared.Dialogue;
using Reign.Client.Actions;
using Reign.Client.Campaign;
using TaleWorlds.CampaignSystem.Settlements;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court;
#endif
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using Reign.Client.Platform.Integration;
using Reign.Client.Relationships.Campaign;
using Reign.Client.WorldSimulation.Actions;
#if !REIGN_EXCLUDE_COURT
using Reign.Client.Court.Campaign;
#endif
using Reign.Client.Platform.Runtime;

namespace Reign.Client.Dialogue.UI
{
    public sealed class ReignActionChoiceVM : ViewModel
    {
        private readonly Action _select;
        public ReignActionChoiceVM(string label, string detail, bool enabled, Action select) { Label = label; Detail = detail; Enabled = enabled; _select = select; }
        [DataSourceProperty] public string Label { get; }
        [DataSourceProperty] public string Detail { get; }
        [DataSourceProperty] public bool Enabled { get; }
        [DataSourceProperty] public bool Disabled => !Enabled;
        public void ExecuteSelect() { if (Enabled) _select(); }
    }

    public sealed class ReignActionBuilderVM : ViewModel
    {
        private readonly IReadOnlyList<Hero> _participants;
        private readonly Action<ActionAgreement> _accept;
        private readonly Action _cancel;
        private readonly bool _correspondence;
        private readonly bool _developer;
        private readonly string _weddingId;
        private readonly TavernHouseActionContext _tavern;
        private readonly Func<ReignSightingPicker.Person, bool> _insertSighting;
        private ReignSightingPicker _sightingPicker;
        private ReignSightingPicker.Row _sightingSubject;
        private bool _sightingStep;
        private bool _lordDropdownOpen;
        private Action _onClose;
        private string _pickerText = "";
        private bool _townDropdownOpen;
        private bool HasMarriageDraft => _agreement.Clauses.Any(c => c.ActionId == "marriage.propose");
        private readonly Stack<Action> _back = new Stack<Action>();
        private ActionAgreement _agreement;
        private ActionClause _clause;
        private Action _renderStep;
        private bool _playerActs;
        private string _search = "", _entry = "1", _title = "Begin your sentence", _error = "", _category = "";
        private bool _entryVisible, _review;
        private int _parameterIndex;
        private int _editIndex = -1;
        private Action<string> _entryAccept;
        private bool _finalized;
        private int _renderGeneration;
        private List<ActionParameter> _parameters;
        public ReignActionBuilderVM(IReadOnlyList<Hero> participants, Action<ActionAgreement> accept, Action cancel, ActionAgreement existing = null,
            bool correspondence = false, string weddingId = "", TavernHouseActionContext tavern = null, bool developer = false)
            : this(participants, accept, cancel, existing, correspondence, weddingId, tavern, developer, null) { }

        internal ReignActionBuilderVM(IReadOnlyList<Hero> participants, Action<ActionAgreement> accept, Action cancel, ActionAgreement existing,
            bool correspondence, string weddingId, TavernHouseActionContext tavern, bool developer, Func<ReignSightingPicker.Person, bool> insertSighting)
        {
            _participants = participants; _accept = accept; _cancel = cancel;
            _correspondence = correspondence; _developer = developer;
            _weddingId = weddingId; _tavern = tavern;
            _insertSighting = insertSighting;
            if (TavernHouseVisitAction.Contains(existing) && (tavern == null || TavernHouseVisitAction.Validate(existing, tavern).Count > 0)) existing = null;
            _agreement = existing == null ? new ActionAgreement { PlayerId = Hero.MainHero.StringId, ProposerId = Hero.MainHero.StringId,
                Origin = ActionOrigin.Conversation, CreatedDay = ReignActionService.Now,
                Channel = correspondence ? AgreementChannel.Correspondence : AgreementChannel.InPerson } : ReignActionService.Copy(existing);
            if (_developer) _agreement.Channel = correspondence ? AgreementChannel.Correspondence : AgreementChannel.InPerson;
            Choices = new MBBindingList<ReignActionChoiceVM>();
            if (_agreement.Clauses.Count > 0) ShowReview(); else ShowOpening();
        }
        [DataSourceProperty] public MBBindingList<ReignActionChoiceVM> Choices { get; }
        [DataSourceProperty] public string Title => _title;
        [DataSourceProperty] public string Recipient => string.IsNullOrEmpty(_agreement.NpcId) ? "Choose your words" : "To " + ReignActionService.HeroById(_agreement.NpcId)?.Name;
        [DataSourceProperty] public string Sentence
        {
            get
            {
                if (_sightingStep) return _sightingSubject == null ? "Have you seen…?"
                    : SightingQuestion(_sightingSubject.Person.Name);
                if (_clause?.ActionId == TavernHouseVisitAction.Id && !_review)
                {
                    if (!_clause.Arguments.ContainsKey("participant1")) return "I wish to arrange a private visit…";
                    var preview = ReignActionService.Copy(_agreement); preview.Clauses = new List<ActionClause> { _clause };
                    return TavernHouseVisitAction.Sentence(preview, _tavern) + ".";
                }
                if (_clause != null && !_review)
                    return (_agreement.Clauses.Count == 0 ? "" : ActionComposer.ReviewedTerms(_agreement).TrimEnd('.') + " ")
                        + ReignActionLanguage.Subject(_playerActs, _agreement.Clauses.Count) + ReignActionLanguage.ReviewVerb(ReignActionCatalog.Find(_clause.ActionId), _playerActs)
                        + " " + string.Join(" ", _labels.Values);
                return _pickerText.Length != 0 ? _pickerText
                    : _agreement.Clauses.Count == 0 ? "Your action sentence will appear here." : ActionComposer.PlayerSentence(_agreement);
            }
        }
        [DataSourceProperty] public string Error => _error;
        [DataSourceProperty]
        public string Search
        {
            get => _search;
            set
            {
                string search = value ?? "";
                if (_search == search) return;
                _search = search;
                OnPropertyChangedWithValue(_search);
                _renderStep?.Invoke();
            }
        }
        [DataSourceProperty] public string Entry { get => _entry; set { _entry = value ?? ""; OnPropertyChangedWithValue(_entry); } }
        [DataSourceProperty] public bool EntryVisible => _entryVisible;
        [DataSourceProperty] public bool CanAccept => _sightingStep ? _sightingSubject != null : _review && _agreement.Clauses.Count > 0;
        [DataSourceProperty] public bool CanBack => _back.Count > 0;
        [DataSourceProperty] public bool SearchVisible => _sightingStep ? _lordDropdownOpen && _sightingSubject == null : !_entryVisible && !_review;
        [DataSourceProperty] public string SearchHint => _sightingStep ? "Type a lord’s name…" : "Search…";
        private void Refresh()
        {
            foreach (string property in new[] { nameof(Title), nameof(Recipient), nameof(Sentence), nameof(Error), nameof(EntryVisible), nameof(CanAccept), nameof(CanBack), nameof(SearchVisible), nameof(SearchHint) }) OnPropertyChanged(property);
        }
        private void Step(string title, Action render, bool entry = false, bool review = false, bool sighting = false)
        {
            // Gauntlet can synchronously feed Search back through the data binding.
            // A previous step's closure must never see the restored draft.
            int generation = ++_renderGeneration;
            _renderStep = null;
            _title = title; _entryVisible = entry; _review = review; _search = ""; _error = "";
            _sightingStep = sighting;
            _entryAccept = null;
            OnPropertyChanged(nameof(Search));
            _search = "";
            render();
            if (generation != _renderGeneration) return;
            _renderStep = render;
            Refresh();
        }
        private void Choice(string label, Action select, bool enabled = true, string detail = "")
        {
            if (_search.Length > 0 && label.IndexOf(_search, StringComparison.CurrentCultureIgnoreCase) < 0 && detail.IndexOf(_search, StringComparison.CurrentCultureIgnoreCase) < 0) return;
            Choices.Add(new ReignActionChoiceVM(label, detail, enabled, select));
        }
        private void Forward(Action next, Action back)
        {
            // Each history entry owns its draft and parameter context. Later clauses cannot
            // overwrite the state captured by a previous Back button.
            var agreement = ReignActionService.Copy(_agreement);
            var clause = _clause == null ? null : Newtonsoft.Json.JsonConvert.DeserializeObject<ActionClause>(Newtonsoft.Json.JsonConvert.SerializeObject(_clause));
            var parameters = _parameters?.ToList();
            var labels = new Dictionary<string, string>(_labels);
            int parameterIndex = _parameterIndex;
            int editIndex = _editIndex;
            string entry = _entry, category = _category;
            bool playerActs = _playerActs;
            _back.Push(() =>
            {
                _agreement = agreement; _clause = clause; _parameters = parameters; _parameterIndex = parameterIndex;
                _entry = entry; _category = category; _playerActs = playerActs;
                _editIndex = editIndex;
                _labels.Clear(); foreach (var kv in labels) _labels[kv.Key] = kv.Value;
                back();
            });
            next();
        }
        private void ShowOpening() => Step(_developer ? "Dev Mode · Choose an action sentence" : "Begin your sentence", () =>
        {
            Choices.Clear();
            if (_insertSighting != null)
                Choice("Ask about a lord…", () => Forward(OpenLordPicker, ShowOpening));
            if (_tavern != null)
                Choice("I wish to arrange a private visit…", () => Forward(() =>
                {
                    _playerActs = true; _agreement.NpcId = _tavern.MadamId;
                    BeginClause(ReignActionCatalog.Find(TavernHouseVisitAction.Id));
                }, ShowOpening));
            Choice("I would like you…", () => { _playerActs = false; Forward(ChoosePerson, ShowOpening); });
            Choice("I wish to…", () => { _playerActs = true; Forward(ChoosePerson, ShowOpening); });
            var coordinator = ReignServices.Relationship;
            if (ReignRelationshipCampaignBehavior.WeddingFeatureReady)
            {
                foreach (var offer in coordinator.OpenMarriageOffers(_participants))
                    Choice("Marriage offer from " + ReignActionService.HeroById(offer.LeaderId)?.Name
                        + " for " + (ReignActionService.HeroById(offer.PlayerMatchId)?.Name?.ToString() ?? offer.PlayerMatchId)
                        + " and " + (ReignActionService.HeroById(offer.ProspectId)?.Name?.ToString() ?? offer.ProspectId),
                        () => Forward(() => ShowMarriageOffer(offer), ShowOpening), true,
                        ReignRelationshipCampaignBehavior.DescribeMarriageOffer(offer));
                foreach (var spouse in _participants.Where(h => coordinator.CanAppealWedding(_weddingId, h)))
                    Choice("Ask " + spouse.Name + " to call off the wedding…",
                        () => Forward(() => ShowWeddingAppeal(spouse), ShowOpening));
                if (_weddingId.Length != 0 && coordinator.Wedding(_weddingId)?.PlayerSpouse == true)
                    Choice("Withdraw from my wedding…", () => Forward(ConfirmWeddingWithdrawal, ShowOpening));
                foreach (var leader in _participants.Where(h => coordinator.PlayerMarriageCandidates(h).Any()))
                    Choice("Propose an arranged marriage to " + leader.Name + "…",
                        () => Forward(() => ChooseMarriageMember(leader), ShowOpening));
            }
            var channel = _correspondence ? AgreementChannel.Correspondence : AgreementChannel.InPerson;
            if (!_developer && coordinator != null)
            {
                foreach (var ruler in _participants)
                    foreach (var invitation in coordinator.RulerInvitationsFor(ruler, !_correspondence))
                    {
                        if (ReignServices.Agreement.Offers.Any(offer => offer.State == AgreementState.Counteroffered
                            && offer.Clauses.Any(clause => ReignRulerRecruitment.IsAction(clause.ActionId)
                                && ReignActionService.Arg(clause, "terms.invitationId") == invitation.Id)) && !_correspondence)
                            continue;
                        string service = invitation.ActionId == ReignRulerRecruitment.Mercenary ? "mercenary service" : "vassalage";
                        Choice(ruler.Name + "'s invitation to discuss " + service,
                            () => Forward(() => ReviewRulerInvitation(coordinator, invitation, ruler), ShowOpening));
                    }
            }
            string campaign = ReignServerClient.GetCampaignId(), timeline = ReignServices.WorldHistory?.TimelineId ?? "main";
            foreach (var pending in ReignServices.Agreement?.Offers.Where(a => _participants.Any(h => h.StringId == a.NpcId)
                && ActionNegotiation.IsPendingNpcOffer(a, Hero.MainHero.StringId, a.NpcId,
                    ReignActionConversationPolicy.ConversationContextId(campaign, timeline, a.NpcId),
                    a.Channel == AgreementChannel.Unknown ? AgreementChannel.Unknown : channel, ReignActionService.Now)
                && (!_developer || a.Clauses.All(c => c.ActionId.StartsWith("npc_life.", StringComparison.Ordinal)))
                && (!TavernHouseVisitAction.Contains(a) || _tavern != null && TavernHouseVisitAction.Validate(a, _tavern).Count == 0)) ?? Enumerable.Empty<ActionAgreement>())
                Choice("Review offer from " + ReignActionService.HeroById(pending.NpcId)?.Name,
                    () => Forward(() => { _agreement = ReignActionService.Copy(pending); ShowReview(); }, ShowOpening), true,
                    "Your reply if you accept — " + ActionComposer.PlayerSentence(pending));
        });
        private void ReviewRulerInvitation(ReignRelationshipCampaignBehavior coordinator, ReignRulerInvitation invitation, Hero ruler)
        {
            Step("Invitation from " + ruler.Name, () =>
            {
                Choices.Clear();
                if (!_correspondence)
                    Choice("Review the ruler's standard terms", () =>
                    {
                        var offer = coordinator.StandardRulerOffer(invitation, ruler);
                        if (offer == null) { ShowError("The ruler cannot offer service under the current circumstances."); return; }
                        _agreement = ReignActionService.Copy(offer);
                        ShowReview();
                    });
                else Choice("Speak to " + ruler.Name + " in person to negotiate", () => { }, false);
                Choice("Decline the invitation", () => { coordinator.DeclineRulerInvitation(invitation); _cancel(); });
            });
        }

        private void ShowMarriageOffer(ReignPlayerMarriageOffer offer)
        {
            _agreement.NpcId = offer.LeaderId;
            Step("Answer the arranged marriage offer", () =>
            {
                Choices.Clear();
                string terms = ReignRelationshipCampaignBehavior.DescribeMarriageOffer(offer);
                string deadline = "Offer expires on campaign day " + offer.ExpiresDay.ToString("0.00", CultureInfo.InvariantCulture) + ".";
                Choice("Accept this marriage proposal", () => ConfirmMarriageReply(offer, "accept", terms), offer.Open, terms);
                Choice("Refuse this marriage proposal", () => ConfirmMarriageReply(offer, "refuse", terms), offer.Open, deadline);
                var towns = ReignServices.Relationship.MeetingTowns(offer, _correspondence).ToList();
                if (towns.Count != 0)
                    Choice("Request a meeting with " + ReignActionService.HeroById(offer.ProspectId)?.Name + "…",
                        () => Forward(() => ShowTownPicker("Request a meeting", terms, towns.Select(row =>
                        {
                            int hours = (int)Math.Ceiling(row.Item2 * 24);
                            string eta = hours < 24 ? hours + " hr" : (hours / 24) + " d " + (hours % 24) + " hr";
                            return (row.Item1, eta);
                        }).ToList(), town => ReplyToMarriage(offer, "meeting", town.StringId)), () =>
                        {
                            _pickerText = "";
                            ShowMarriageOffer(offer);
                        }), true, _correspondence ? "Estimates include the courier." : "Choose a town and see the arrival estimate.");
            });
        }

        private void ConfirmMarriageReply(ReignPlayerMarriageOffer offer, string reply, string terms)
        {
            string sentence = (reply == "accept" ? "I accept your proposal for " : "I refuse your proposal for ") + terms;
            Forward(() => Step(_correspondence ? "Confirm courier reply" : "Confirm your reply", () =>
            {
                Choices.Clear();
                Choice(_correspondence ? "Send this reply" : "Give this reply", () => ReplyToMarriage(offer, reply), offer.Open, sentence);
            }), () => ShowMarriageOffer(offer));
        }

        private void ReplyToMarriage(ReignPlayerMarriageOffer offer, string response, string venue = "")
        {
            var leader = _participants.FirstOrDefault(h => h.StringId == offer.LeaderId);
            string result = ReignServices.Relationship.AnswerMarriageOffer(offer.Id, leader, response, _correspondence, venue);
            InformationManager.DisplayMessage(new InformationMessage(result));
            _cancel();
        }

        private void ChooseMarriageMember(Hero leader)
        {
            var pairs = ReignServices.Relationship.PlayerMarriageCandidates(leader).ToList();
            Step("Choose the member of your clan", () =>
            {
                Choices.Clear();
                foreach (var hero in pairs.Select(row => row.Item1).Distinct().OrderBy(h => h.Name.ToString()))
                    Choice(hero.Name.ToString(), () => Forward(() => Step("Choose the proposed spouse", () =>
                    {
                        Choices.Clear();
                        foreach (var pair in pairs.Where(row => row.Item1 == hero).OrderBy(row => row.Item2.Name.ToString()))
                            Choice(pair.Item2.Name.ToString(), () => Forward(() => DraftMarriage(leader, pair.Item1, pair.Item2),
                                () => ChooseMarriageMember(leader)));
                    }), () => ChooseMarriageMember(leader)));
            });
        }

        private void DraftMarriage(Hero leader, Hero clanMember, Hero spouse)
        {
            var coordinator = ReignServices.Relationship;
            _agreement = coordinator.QuotePlayerMarriage(Guid.NewGuid().ToString("N"), clanMember, spouse, leader, false);
            _agreement.Origin = ActionOrigin.Conversation;
            _agreement.ProposerId = Hero.MainHero.StringId;
            if (_developer) _agreement.Channel = _correspondence ? AgreementChannel.Correspondence : AgreementChannel.InPerson;
            var proposal = new ActionClause { ActionId = "marriage.propose", ActorId = _agreement.PlayerId, RecipientId = leader.StringId };
            proposal.Arguments["playerMatchId"] = clanMember.StringId;
            proposal.Arguments["prospectId"] = spouse.StringId;
            _agreement.Clauses.Insert(0, proposal);
            _playerActs = true;
            ChangedTerm();
        }

        private void ShowWeddingAppeal(Hero spouse)
        {
            _agreement.NpcId = spouse.StringId;
            Entry = "";
            Step("Why should " + spouse.Name + " call off the wedding?", () => Choices.Clear(), true);
            _entryAccept = reason =>
            {
                if (reason.Length == 0 || reason.Length > 500) { ShowError("Enter a reason of up to 500 characters."); return; }
                var appeal = new ActionClause { ActionId = "marriage.appeal", ActorId = Hero.MainHero.StringId, RecipientId = spouse.StringId };
                appeal.Arguments["weddingId"] = _weddingId;
                appeal.Arguments["reason"] = reason;
                _agreement.Clauses.Clear();
                _agreement.Clauses.Add(appeal);
                ChangedTerm();
            };
        }

        private void ConfirmWeddingWithdrawal() => Step("Withdraw from your wedding?", () =>
        {
            Choices.Clear();
            Choice("Call off my wedding", () =>
            {
                if (ReignServices.Relationship?.WithdrawPlayerWedding(_weddingId) == true) _cancel();
                else ShowError("This wedding is no longer active.");
            });
        });

        internal void UseWeddingTownPicker(string couple, List<Settlement> towns, Action<Settlement> select, Action closed)
        {
            _onClose = closed;
            ShowTownPicker("Choose a wedding town", couple, towns.Select(t => (t, "")).ToList(), select);
        }

        internal static bool CanPickLord(Hero hero) => hero != null && hero != Hero.MainHero && hero.IsLord
            && (hero.IsKnownToPlayer || hero.HasMet) && !hero.IsTemplate && !hero.HiddenInEncyclopedia
            && hero.CharacterObject != null && !hero.CharacterObject.HiddenInEncyclopedia
            && LocalSightingInquiry.IsKey(hero.StringId) && LocalSightingInquiry.IsSafeLabel(hero.Name?.ToString());

        internal static string SightingQuestion(string name) =>
            LocalSightingInquiry.PickerQuestion(name, BannerlordConfig.Language == "Русский");

        private void OpenLordPicker()
        {
            // Include established identities regardless of present whereabouts or condition.
            var people = Hero.AllAliveHeroes.Concat(Hero.DeadOrDisabledHeroes).Distinct()
                .Where(CanPickLord).GroupBy(hero => hero.StringId, StringComparer.Ordinal)
                .Where(group => group.Count() == 1).Select(group => group.Single())
                .Select(hero => new ReignSightingPicker.Person(hero.StringId, hero.Name.ToString(),
                    hero.IsKnownToPlayer ? hero.OriginClan?.Name?.ToString() ?? "" : ""));
            _sightingPicker = new ReignSightingPicker(people);
            ClearLordSelection();
        }

        private void ClearLordSelection()
        {
            _sightingSubject = null;
            _lordDropdownOpen = true;
            Step("Who are you asking about?", RenderLordPicker, sighting: true);
        }

        private void RenderLordPicker()
        {
            Choices.Clear();
            if (_sightingSubject != null)
            {
                if (_sightingSubject.Detail.Length > 0)
                    Choices.Add(new ReignActionChoiceVM(_sightingSubject.Person.Name, _sightingSubject.Detail, false, () => { }));
                Choices.Add(new ReignActionChoiceVM("Clear selection", "", true, ClearLordSelection));
                return;
            }
            Choices.Add(new ReignActionChoiceVM(_lordDropdownOpen ? "Choose a lord ▴" : "Choose a lord ▾", "", true, () =>
            {
                _lordDropdownOpen = !_lordDropdownOpen;
                RenderLordPicker();
                Refresh();
            }));
            if (!_lordDropdownOpen) return;
            if (_search.Length != 0)
                Choices.Add(new ReignActionChoiceVM("Clear search", "", true, () => Search = ""));
            const int maximumRows = 50;
            var rows = _sightingPicker.Find(_search).Take(maximumRows + 1).ToList();
            if (rows.Count == 0)
                Choices.Add(new ReignActionChoiceVM("No matching names", "", false, () => { }));
            foreach (var row in rows.Take(maximumRows))
                Choices.Add(new ReignActionChoiceVM(row.Person.Name,
                    row.Selectable ? row.Detail : "These names cannot be distinguished here", row.Selectable, () =>
                    {
                        _sightingSubject = row;
                        Step("Your question", RenderLordPicker, review: true, sighting: true);
                    }));
            if (rows.Count > maximumRows)
                Choices.Add(new ReignActionChoiceVM("Type more of the name to narrow the list", "", false, () => { }));
        }

        private void ShowTownPicker(string title, string description, List<(Settlement Town, string Detail)> towns, Action<Settlement> select)
        {
            _pickerText = description;
            _townDropdownOpen = false;
            Step(title, () =>
            {
                Choices.Clear();
                Choices.Add(new ReignActionChoiceVM(_townDropdownOpen ? "Choose town ▴" : "Choose town ▾", "", true, () =>
                {
                    _townDropdownOpen = !_townDropdownOpen;
                    _renderStep?.Invoke();
                }));
                if (_townDropdownOpen)
                    foreach (var town in towns)
                        Choice(town.Town.Name.ToString(), () => select(town.Town), true, town.Detail);
            });
        }

        private void ChoosePerson()
        {
            if (_participants.Count == 1) { _agreement.NpcId = _participants[0].StringId; ShowVerbs(); return; }
            Step("Who are you addressing?", () =>
            {
                Choices.Clear(); foreach (var hero in _participants.OrderBy(h => h.Name.ToString(), StringComparer.CurrentCultureIgnoreCase))
                    Choice(hero.Name.ToString(), () => { _agreement.NpcId = hero.StringId; Forward(ShowVerbs, ChoosePerson); });
            });
        }
        private void ShowVerbs() => Step("Choose an action", () =>
        {
            Choices.Clear();
            var available = SelectableActions(ReignActionCatalog.All).ToList();
            if (_search.Length > 0)
            {
                AddActionChoices(available, ShowVerbs);
                return;
            }
            var privateVisit = available.FirstOrDefault(d => d.Id == TavernHouseVisitAction.Id);
            if (privateVisit != null)
                Choice(ReignActionLanguage.BrowseCategoryLabel(ActionBrowseCategory.PrivateVisit) + "…", () => Forward(() => BeginClause(privateVisit), ShowVerbs));
            if (available.Any(d => ReignActionLanguage.BrowseCategory(d) == ActionBrowseCategory.Give))
                Choice(ReignActionLanguage.BrowseCategoryLabel(ActionBrowseCategory.Give) + "…", () => Forward(ShowAssets, ShowVerbs), true, "Gold, possessions, troops, prisoners, land, workshops and ships");
            if (available.Any(d => d.Id == "go_to_settlement"))
                Choice("Go to…", () => Forward(() => BeginClause(ReignActionCatalog.Find("go_to_settlement")), ShowVerbs), true, "Castles, towns and villages");
            if (available.Any(d => SupportActions.Contains(d.Id)))
                Choice("Support…", () => Forward(ShowPolitics, ShowVerbs), true, "Political parties, proposals and a future rebellion");
            foreach (var category in available.Select(ReignActionLanguage.BrowseCategory).Distinct().OrderBy(category => category))
            {
                if (category == ActionBrowseCategory.PrivateVisit || category == ActionBrowseCategory.Give) continue;
                var title = ReignActionLanguage.BrowseCategoryLabel(category);
                Choice(title + "…", () => Forward(() => ShowCategory(category), ShowVerbs));
            }
        });
        private static readonly string[] SupportActions = { "government.join_party", "government.back_platform", "government.support_vote", "government.support_nomination",
            "government.endorse_petition", "government.sponsor_petition", "government.seek_petition_adoption", "government.present_petition",
            "government.transfer_mandate", "government.nominate_leader", "government.vote_leader", "pledge_rebellion_support" };
        private bool IsAvailable(ActionDefinition definition) => !ReignRulerRecruitment.IsAction(definition.Id)
            && !TavernHouseVisitAction.Contains(_agreement)
            && (!_correspondence || definition.Id != AgreementRules.RulerInfluenceActionId)
            && ReignActionService.CanBuild(definition, _agreement, _playerActs, _tavern);
        // Keep campaign aliases available to tooling without listing the same objective twice.
        private IEnumerable<ActionDefinition> SelectableActions(IEnumerable<ActionDefinition> definitions)
            => definitions.Where(d => d.ConversationEligible && IsAvailable(d))
                .Where(d => !d.Id.StartsWith("campaign.", StringComparison.Ordinal)
                    || !ReignActionCatalog.All.Any(alias => !alias.Id.StartsWith("campaign.", StringComparison.Ordinal)
                        && alias.ConversationEligible && alias.NativeObjective == d.NativeObjective));

        private void ShowCategory(ActionBrowseCategory category) => Step(ReignActionLanguage.BrowseCategoryLabel(category), () =>
        {
            Choices.Clear();
            var definitions = ReignActionCatalog.All.Where(d => ReignActionLanguage.BrowseCategory(d) == category);
            AddActionChoices(SelectableActions(definitions), () => ShowCategory(category));
        });

        private void AddActionChoices(IEnumerable<ActionDefinition> actions, Action back)
        {
            foreach (var d in actions.OrderBy(d => ReignActionLanguage.ChoiceLabel(d, _playerActs), StringComparer.CurrentCultureIgnoreCase))
            {
                Choice(ReignActionLanguage.ChoiceLabel(d, _playerActs), () => Forward(() => BeginClause(d), back));
            }
        }
        private void ShowAssets() => Step("What will be given?", () =>
        {
            Choices.Clear();
            var definitions = ReignActionCatalog.All.Where(d => ReignActionLanguage.BrowseCategory(d) == ActionBrowseCategory.Give
                && (!HasMarriageDraft || ReignWeddingBargain.IsAsset(d.Id)));
            foreach (var d in SelectableActions(definitions).OrderBy(d => d.Label, StringComparer.CurrentCultureIgnoreCase))
                Choice(d.Label.Substring(5), () => Forward(() => BeginClause(d), ShowAssets));
            if (HasMarriageDraft)
            {
                var giver = ReignActionService.HeroById(_playerActs ? _agreement.PlayerId : _agreement.NpcId);
                var receiver = ReignActionService.HeroById(_playerActs ? _agreement.NpcId : _agreement.PlayerId);
                var captives = giver?.PartyBelongedTo?.LeaderHero == giver ? giver?.PartyBelongedTo?.PrisonRoster
                    .GetTroopRoster().Select(row => row.Character.HeroObject).Where(h => h?.IsPrisoner == true && h != Hero.MainHero).ToList() : null;
                if (receiver != null && captives?.Count > 0)
                    Choice("Release a captive…", () => Forward(() => Step("Which captive will be released?", () =>
                    {
                        Choices.Clear();
                        foreach (var prisoner in captives)
                            Choice(prisoner.Name.ToString(), () =>
                            {
                                _agreement.Clauses.Add(ReignWeddingBargain.Asset(ReignWeddingBargain.ReleasePrisoner, giver, receiver, 1, prisoner.StringId));
                                ChangedTerm();
                            });
                    }), ShowAssets));
            }
        });
        private void ShowPolitics() => Step("What support are you proposing?", () =>
        {
            Choices.Clear();
            AddActionChoices(SelectableActions(ReignActionCatalog.All.Where(d => SupportActions.Contains(d.Id))), ShowPolitics);
        });
        private void BeginClause(ActionDefinition d)
        {
            if (!IsAvailable(d)) { ShowVerbs(); ShowError("This action is no longer available for the selected person."); return; }
            _editIndex = -1;
            _clause = new ActionClause { ActionId = d.Id, ActorId = _playerActs ? _agreement.PlayerId : _agreement.NpcId, RecipientId = _playerActs ? _agreement.NpcId : _agreement.PlayerId };
            if (d.Id == TavernHouseVisitAction.Id)
            {
                TavernHouseVisitAction.Bind(_clause, _tavern); _labels.Clear(); ShowTavernParticipant(1); return;
            }
            if (d.Id == ReignSpouseSeparation.ActionId)
            {
                var spouse = ReignActionService.HeroById(_clause.ActorId)?.Spouse;
                ReignSpouseSeparation.Bind(_agreement, _clause, spouse?.StringId ?? "", spouse?.Clan?.StringId ?? "");
            }
            bool boundRebellion = d.Id == "start_ruling_clan_rebellion" || d.Id == "pledge_rebellion_support";
            if (boundRebellion)
            {
                _clause.Arguments["actorKingdomId"] = Clan.PlayerClan?.Kingdom?.StringId ?? "";
                if (d.Id == "start_ruling_clan_rebellion") _clause.Arguments["actorClanId"] = Clan.PlayerClan?.StringId ?? "";
                else _clause.Arguments["terms.challengedRulerId"] = Clan.PlayerClan?.Kingdom?.Leader?.StringId ?? "";
            }
            _parameters = d.Parameters.Where(p => !p.Automatic && p.Key != "variantId" && p.Key != "equipmentSet" && p.Key != "equipmentSlot" && p.Key != "terms.purpose").ToList();
            if (boundRebellion) _parameters.Clear();
            _labels.Clear();
            _parameterIndex = 0; _category = ""; ShowParameter();
        }
        private void ShowTavernParticipant(int index) => Step("Choose company for this visit", () =>
        {
            Choices.Clear();
            var chosen = Enumerable.Range(1, index - 1).Select(i => TavernHouseVisitAction.Arg(_clause, "participant" + i)).ToList();
            foreach (var person in _tavern.Roster.Where(p => p.Adult && p.Available && !chosen.Contains(p.HeroId)))
                Choice(person.Name, () => Forward(() => NumberEntry("Agreed price for " + person.Name + " (denars; 0 if free)", 0, amount =>
                {
                    if (amount < 0 || amount > int.MaxValue || amount != Math.Floor(amount)) { ShowError("Enter a nonnegative whole-denar amount."); return; }
                    long total = (long)amount + Enumerable.Range(1, index - 1).Sum(i => (long)int.Parse(TavernHouseVisitAction.Arg(_clause, "price" + i), CultureInfo.InvariantCulture));
                    if (total > int.MaxValue) { ShowError("The total is too large. Lower this price."); return; }
                    _clause.Arguments["participant" + index] = person.HeroId;
                    _clause.Arguments["price" + index] = ((int)amount).ToString(CultureInfo.InvariantCulture);
                    _clause.Arguments["totalGold"] = total.ToString(CultureInfo.InvariantCulture);
                    if (index == 4) FinishClause(); else ShowTavernMore(index);
                }), () => ShowTavernParticipant(index)));
        });
        private void ShowTavernMore(int index) => Step("Your visit selections", () =>
        {
            Choices.Clear();
            Choice("Review these names and prices", FinishClause);
            if (_tavern.Roster.Count(p => p.Adult && p.Available) > index)
                Choice("Add another person…", () => Forward(() => ShowTavernParticipant(index + 1), () => ShowTavernMore(index)));
        });
        private void ShowParameter()
        {
            if (_clause == null || _parameters == null) return;
            if (_clause.ActionId == "accept_temporary_party_guest" && ReignServices.RescueConversation?.GuestInvitation(_clause.ActorId) == true)
                _parameters.RemoveAll(p => p.Key == "terms.termKind" || p.Key == "terms.durationDays" || p.Key == "terms.reviewIntervalDays");
            while (_parameterIndex < _parameters.Count && (IsUnusedWageDetail(_parameters[_parameterIndex])
                || SkipGuestDuration(_parameters[_parameterIndex])))
            {
                _clause.Arguments.Remove(_parameters[_parameterIndex].Key);
                _labels.Remove(_parameters[_parameterIndex].Key);
                _parameterIndex++;
            }
            if (_parameterIndex >= _parameters.Count) { FinishClause(); return; }
            var p = _parameters[_parameterIndex];
            if (p.Choices.Length > 0)
            {
                Step("Select " + p.Label.ToLowerInvariant(), () => { Choices.Clear(); UnspecifiedChoice(p); foreach (string choice in p.Choices.Where(v => ReignActionService.CanSelect(_clause, p, v))) Choice(ChoiceLabel(choice), () => Pick(p, choice, ChoiceLabel(choice))); });
                return;
            }
            if (p.Kind == "settlement" && _category.Length == 0)
            {
                Step("Choose a destination type", () =>
                {
                    Choices.Clear();
                    UnspecifiedChoice(p);
                    foreach (string kind in new[] { "castle", "town", "village" })
                        if (ReignActionEntities.Find(p.Kind, _clause.ActorId, category: kind, clause: _clause)
                            .Any(r => r.Available && ReignActionService.CanSelect(_clause, p, r.Id)))
                            Choice(char.ToUpperInvariant(kind[0]) + kind.Substring(1) + "s", () => { _category = kind; Forward(ShowParameter, () => { _category = ""; ShowParameter(); }); });
                }); return;
            }
            bool value = AgreementRules.IsNumericKind(p.Kind) || p.Kind == "text";
            if (value) { Entry = ReignActionService.Arg(_clause, p.Key, _clause.ActionId.StartsWith("npc_life.", StringComparison.Ordinal)
                ? p.Key == "stayDays" ? "3" : p.Key == "awayDays" ? "5" : p.Key == "waitDays" ? "0" : ""
                : p.Kind == "quantity" ? "1" : ""); Step(p.Label, () => { Choices.Clear(); UnspecifiedChoice(p); }, true); return; }
            Step("Select " + p.Label.ToLowerInvariant(), () =>
            {
                Choices.Clear();
                UnspecifiedChoice(p);
                if (p.Kind == "governmentPetition") Choice("Prepare a new petition…", () => Forward(() => PrepareInlinePetition(p), ShowParameter), true,
                    "Review a real law or civic mandate and return to this unsent conversation.");
                var rows = ReignActionEntities.Find(p.Kind, _clause.ActorId, _search, _category, _clause);
                foreach (var r in rows.Where(r => r.Available && ReignActionService.CanSelect(_clause, p, r.Id)))
                    Choice(r.Label, () => { if (p.Kind == "item") foreach (string key in new[] { "variantId", "equipmentSet", "equipmentSlot" }) _clause.Arguments.Remove(key); foreach (var kv in r.Arguments) _clause.Arguments[kv.Key] = kv.Value; Pick(p, r.Id, r.Label); }, r.Available,
                        r.Available ? r.Quantity > 0 ? r.Quantity + " available" : "" : r.Reason);
                ExplainEmptyClanSelection(p);
            });
#if !REIGN_EXCLUDE_COURT
            if (p.Kind == "spySocialItem" && ReignServices.Court != null)
                _ = LoadSocialChoicesAsync(_clause, _renderStep);
#endif
        }
        private void ExplainEmptyClanSelection(ActionParameter parameter)
        {
            if (Choices.Count != 0 || _clause.ActionId != "join_clan" || !parameter.Required
                || parameter.Key != "targetClanId" || parameter.Kind != "clan") return;

            // Choice() would filter out the hint itself when a search has no matches.
            bool searching = _search.Length > 0;
            string detail = searching ? "Clear the search to see available clans."
                : _clause.ActorId == _agreement.PlayerId
                    ? "To join a clan, ask its leader. To recruit someone, go back and choose “I would like you…”."
                    : "You must lead a clan they don’t already belong to.";
            Choices.Add(new ReignActionChoiceVM(searching ? "No eligible clan matches your search" : "No eligible clan",
                detail, false, () => { }));
        }

        private bool GuestServiceTerm => _clause?.ActionId == "accept_temporary_party_guest"
            || _clause?.ActionId == "renew_temporary_party_guest";

        private bool SkipGuestDuration(ActionParameter parameter) => GuestServiceTerm
            && parameter.Key == "terms.durationDays" && ReignActionService.Arg(_clause, "terms.termKind") != "fixed";

        private void UnspecifiedChoice(ActionParameter parameter)
        {
            // This navigation option stays first even when the entity search has no matches.
            if (!parameter.Required && !(GuestServiceTerm && parameter.Key == "terms.durationDays"))
                Choices.Add(new ReignActionChoiceVM("Leave unspecified", "", true, () => Pick(parameter, "", "")));
        }

        private void PrepareInlinePetition(ActionParameter parameter)
        {
            var government = ReignServices.Government;
            Step("Which kingdom will receive your petition?", () => {
                Choices.Clear();
                foreach (var kingdom in Kingdom.All.Where(k => government?.GetParticipationAccess(k.StringId, Hero.MainHero).Prepare == true))
                    Choice(kingdom.Name.ToString(), () => Forward(() => SelectInlineProposal(parameter, kingdom.StringId), () => PrepareInlinePetition(parameter)));
            });
        }
        private void SelectInlineProposal(ActionParameter parameter, string kingdomId)
        {
            var government = ReignServices.Government;
            Step("Choose the exact measure and target", () => {
                Choices.Clear();
                foreach (var row in government.GetParticipationProposalChoices(kingdomId, Hero.MainHero).OfType<Newtonsoft.Json.Linq.JObject>())
                {
                    string id = row.Value<string>("proposalId"), title = row.Value<string>("label"), detail = row.Value<string>("description");
                    Choice(title, () => Forward(() => {
                        Step("Review petition · " + title, () => {
                            Choices.Clear(); Choice("Save and submit for sponsorship", () => {
                                if (!government.PrepareGovernmentPetition(kingdomId, id, "", Hero.MainHero, out string petitionId, out string reason)
                                    || !government.SubmitGovernmentPetition(petitionId, Hero.MainHero, out reason)) { ShowError(reason); return; }
                                var petition = government.Participation.Petitions.Single(x => x.Id == petitionId);
                                _clause.Arguments["petitionRevision"] = petition.Revision.ToString();
                                Pick(parameter, petitionId, petition.Title);
                            }, true, detail + " No money is spent and no public slot is reserved.");
                        });
                    }, () => SelectInlineProposal(parameter, kingdomId)), row.Value<bool?>("available") == true, detail);
                }
            });
        }
        private bool IsUnusedWageDetail(ActionParameter parameter)
        {
            if (_clause.ActionId != "accept_temporary_party_guest" && _clause.ActionId != "renew_temporary_party_guest") return false;
            if (parameter.Key != "terms.wagePeriodDays" && parameter.Key != "terms.wageRecipientHeroStringId") return false;
            return !_clause.Arguments.TryGetValue("terms.wageGold", out var wage)
                || !decimal.TryParse(wage, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0;
        }
#if !REIGN_EXCLUDE_COURT
        private async Task LoadSocialChoicesAsync(ActionClause clause, Action render)
        {
            string error = "";
            try { await ReignServices.Court.LoadAgreementSocialChoicesAsync(clause).ConfigureAwait(false); }
            catch (Exception ex) { error = ex.Message; }
            await ReignMainThread.InvokeAsync(() =>
            {
                if (_finalized || !ReferenceEquals(_clause, clause) || _renderStep != render) return;
                _error = error; render(); Refresh();
            }).ConfigureAwait(false);
        }
#endif
        public override void OnFinalize() { _finalized = true; _onClose?.Invoke(); base.OnFinalize(); }
        private readonly Dictionary<string, string> _labels = new Dictionary<string, string>();
        private static string ChoiceLabel(string value) => value == "true" ? "Yes" : value == "false" ? "No"
            : value.Length == 0 ? "" : char.ToUpperInvariant(value[0]) + value.Substring(1).Replace('_', ' ');
        private void Pick(ActionParameter p, string value, string label)
        {
            if (_clause == null || _parameters == null || _parameterIndex >= _parameters.Count || _parameters[_parameterIndex] != p) return;
            if (GuestServiceTerm && p.Key == "terms.termKind" && value == "open_ended")
            {
                _clause.Arguments.Remove("terms.durationDays");
                _labels.Remove("terms.durationDays");
                _clause.DurationDays = 0;
            }
            if (GuestServiceTerm && p.Key == "terms.durationDays") _clause.DurationDays = 0;
            if (_clause.ActionId == ReignNegotiatedRelease.ActionId && p.Key == "prisonerId"
                && ReignActionService.Arg(_clause, p.Key) != value)
            {
                _clause.Arguments.Remove("custodianId");
                _clause.Arguments.Remove("capturedAt");
            }
            if (p.Key == "terms.wageGold" && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var wage) && wage == 0)
                value = label = "";
            if (value.Length > 0) _clause.Arguments[p.Key] = value; else _clause.Arguments.Remove(p.Key);
            _labels[p.Key] = label; int previous = _parameterIndex; _parameterIndex++; _category = "";
            Forward(ShowParameter, () => { _parameterIndex = previous; ShowParameter(); });
        }
        public void ExecuteNext()
        {
            if (_entryVisible && _entryAccept != null) { _entryAccept(Entry.Trim()); return; }
            if (!_entryVisible || _clause == null || _parameters == null || _parameterIndex >= _parameters.Count) return;
            var p = _parameters[_parameterIndex];
            if (GuestServiceTerm && p.Key == "terms.durationDays" && Entry.Trim().Length == 0)
            { ShowError("Enter the length of the fixed stay in days."); return; }
            string parameterError = AgreementRules.ValidateParameterValue(p, Entry.Trim());
            if (parameterError.Length > 0) { _error = parameterError; Refresh(); return; }
            Pick(p, Entry.Trim(), Entry.Trim());
        }
        private void FinishClause()
        {
            if (_clause.ActionId == "npc_life.summon_meeting" || _clause.ActionId == "npc_life.change_meeting") _clause.Arguments.Remove("arrivalDays");
            if (_editIndex >= 0) _agreement.Clauses[_editIndex] = _clause; else _agreement.Clauses.Add(_clause);
            _clause = null; _editIndex = -1;
            _agreement.Revise(); ReignActionWording.Render(_agreement);
            ShowReview();
        }
        private void ShowReview() => Step(_developer ? "Apply in Dev Mode" : _agreement.ProposerId != _agreement.NpcId ? "Your sentence"
            : _agreement.NpcAcceptedHash.Length > 0 ? "Your reply if you accept" : "Your counteroffer", () =>
        {
            Choices.Clear();
            if (_developer && _agreement.NpcAcceptedHash == _agreement.TermsHash()) return;
            if (TavernHouseVisitAction.Contains(_agreement))
            {
                if (_agreement.NpcAcceptedHash == _agreement.TermsHash())
                    Choice("Decline this offer", () => { ReignServices.Agreement.DeclineOffer(_agreement.Id, _agreement.TermsHash()); _cancel(); });
                Choice("Change the names or prices…", () => Forward(() =>
                {
                    _clause = new ActionClause { ActionId = TavernHouseVisitAction.Id, ActorId = _agreement.PlayerId, RecipientId = _agreement.NpcId };
                    TavernHouseVisitAction.Bind(_clause, _tavern); _editIndex = 0; _playerActs = true; ShowTavernParticipant(1);
                }, ShowReview));
                return;
            }
            if (AgreementRules.IsPlayerDeclaration(_agreement))
            {
                if (_developer) return;
                if (_agreement.Clauses[0].ActionId == AgreementRules.RulerInfluenceActionId)
                {
                    var ruler = ReignActionService.HeroById(_agreement.NpcId);
                    int chance = ruler == null ? 0 : ReignRulerPolicy.InfluenceChance(ruler.GetRelation(Hero.MainHero));
                    Choice("One attempt when you send this appeal", () => { }, false, chance + "% chance of persuasion at your current relation.");
                    return;
                }
                Choice("Declared when you send this message", () => { }, false, "The ruler cannot veto it. You can still go Back or Cancel.");
                return;
            }
            if (_agreement.Clauses.Count == 1 && ReignRulerRecruitment.IsAction(_agreement.Clauses[0].ActionId))
            {
                var clause = _agreement.Clauses[0];
                bool mercenary = clause.ActionId == ReignRulerRecruitment.Mercenary;
                string key = mercenary ? "terms.awardMultiplier" : "terms.signingGrant";
                string label = mercenary ? "Denars per influence" : "Signing grant in denars";
                if (_agreement.NpcAcceptedHash == _agreement.TermsHash())
                    Choice("Decline these terms", () => { ReignServices.Agreement.DeclineOffer(_agreement.Id, _agreement.TermsHash()); _cancel(); });
                Choice("Make a counteroffer", () =>
                {
                    string prior = ReignActionService.Arg(clause, key);
                    ReignRulerRecruitment.TryReadNumber(prior, 0, int.MaxValue, out int amount);
                    Forward(() => NumberEntry(label, amount, value =>
                    {
                        if (value != Math.Floor(value) || value < (mercenary ? 1 : 0) || value > int.MaxValue)
                        { ShowError("Enter a valid whole amount."); return; }
                        string updated = ((int)value).ToString(CultureInfo.InvariantCulture);
                        if (updated == prior) { ShowError("Change the amount to make a counteroffer."); return; }
                        clause.Arguments[key] = updated;
                        ChangedTerm();
                    }), ShowReview);
                });
                return;
            }
            if (_agreement.Clauses.Any(c => c.ActionId == "marriage.appeal")) return;
            if (_agreement.NpcAcceptedHash == _agreement.TermsHash())
                Choice("Decline this offer", () => { ReignServices.Agreement.DeclineOffer(_agreement.Id, _agreement.TermsHash()); _cancel(); });
            Choice(_playerActs ? "and I will give…" : "and you will give…", () => Forward(ShowAssets, ShowReview));
            Choice(_playerActs ? "and you will give…" : "and I will give…", () => { _playerActs = !_playerActs; Forward(ShowAssets, () => { _playerActs = !_playerActs; ShowReview(); }); });
            if (!HasMarriageDraft) Choice("Add another action…", () => Forward(ShowVerbs, ShowReview));
            if (_agreement.Clauses.Any(c => c.ActionId != "marriage.propose"))
                Choice(HasMarriageDraft ? "Edit the consideration…" : "Edit a term or its timing…", () => Forward(ChooseTerm, ShowReview));
            if (!HasMarriageDraft && _agreement.Clauses.Any(c => c.ActionId == "give.gold"))
                Choice(_agreement.AdvancePayment ? "Payment: in advance" : "Payment: after verified fulfillment", () =>
                {
                    _agreement.AdvancePayment = !_agreement.AdvancePayment;
                    _agreement.Revise(); ReignActionWording.Render(_agreement); ShowReview();
                });
        }, review: true);

        private void ChooseTerm() => Step("Choose a term to edit", () =>
        {
            Choices.Clear();
            for (int i = 0; i < _agreement.Clauses.Count; i++)
            {
                int index = i; var term = _agreement.Clauses[i];
                Choice((i + 1) + ". " + ReignActionLanguage.ChoiceLabel(ReignActionCatalog.Find(term.ActionId), term.ActorId == _agreement.PlayerId),
                    () => Forward(() => TermOptions(index), ChooseTerm), true, term.DisplayText);
            }
        });
        private void TermOptions(int index) => Step("Edit this term", () =>
        {
            Choices.Clear(); var term = _agreement.Clauses[index];
            if (term.ActionId == "marriage.propose") return;
            if (term.ActionId != "pledge_rebellion_support" && term.ActionId != ReignWeddingBargain.ReleasePrisoner) Choice("Change its selections…", () => Forward(() =>
            {
                _clause = Newtonsoft.Json.JsonConvert.DeserializeObject<ActionClause>(Newtonsoft.Json.JsonConvert.SerializeObject(term));
                _editIndex = index; _playerActs = term.ActorId == _agreement.PlayerId;
                _clause.Arguments.Remove("terms.purpose");
                _parameters = ReignActionCatalog.Find(term.ActionId).Parameters.Where(p => !p.Automatic && !new[] { "variantId", "equipmentSet", "equipmentSlot", "terms.purpose" }.Contains(p.Key)).ToList();
                _parameterIndex = 0; _labels.Clear(); _category = ""; ShowParameter();
            }, () => TermOptions(index)));
            if (!HasMarriageDraft && term.ActionId != ReignSpouseSeparation.ActionId && term.ActionId != ReignNegotiatedRelease.ActionId)
                Choice("Set when it happens…", () => Forward(() => TimingOptions(index), () => TermOptions(index)));
            if (!HasMarriageDraft && new[] { "give.gold", "give.item", "give.troop", "give.prisoner" }.Contains(term.ActionId))
                Choice("Split into installments…", () => Forward(() => NumberEntry("Number of installments (1–365)", term.Installments, count =>
                {
                    if (count < 1 || count > 365 || count != Math.Floor(count)) { ShowError("Enter a whole number from 1 to 365."); return; }
                    if (count == 1) { term.Installments = 1; term.IntervalDays = 0; ChangedTerm(); return; }
                    NumberEntry("Days between installments", Math.Max(1, term.IntervalDays), interval =>
                    {
                        if (interval <= 0) { ShowError("The interval must be greater than zero."); return; }
                        term.Installments = (int)count; term.IntervalDays = interval; term.DueDay = Math.Max(term.DueDay, ReignActionService.Now); term.Timing = TermTiming.Installment; ChangedTerm();
                    });
                }), () => TermOptions(index)), true, "The displayed quantity is delivered in each installment.");
            Choice("Remove this term", () => { _agreement.Clauses.RemoveAt(index); _agreement.Revise(); ReignActionWording.Render(_agreement); _back.Clear(); if (_agreement.Clauses.Count == 0) ShowOpening(); else ShowReview(); });
        });
        private void TimingOptions(int index) => Step("When should this happen?", () =>
        {
            Choices.Clear(); var term = _agreement.Clauses[index];
            Choice("As soon as delivery and the bargain allow", () => { term.DueDay = 0; term.ConditionKind = ""; term.ConditionTargetId = ""; term.Timing = TermTiming.Immediate; ChangedTerm(); });
            Choice("After a number of days…", () => Forward(() => NumberEntry("Days from now", 1, days =>
            {
                if (days < 0 || days > 3650) { ShowError("Enter between zero and 3,650 days."); return; }
                term.DueDay = ReignActionService.Now + days; term.ConditionKind = "day"; term.ConditionTargetId = ""; term.Timing = TermTiming.OnCondition; ChangedTerm();
            }), () => TimingOptions(index)));
            foreach (var option in new[] { new[] { "arrival", "Arrival at…", "settlement" }, new[] { "release", "Release of prisoner…", "hero" },
                new[] { "ownership", "Ownership of…", "settlement" }, new[] { "peace", "Peace with…", "kingdom" }, new[] { "war", "War with…", "kingdom" } })
                Choice(option[1], () => Forward(() => Step(option[1], () =>
                {
                    Choices.Clear(); foreach (var target in ReignActionEntities.Find(option[2], term.ActorId, _search))
                        Choice(target.Label, () => { term.ConditionKind = option[0]; term.ConditionTargetId = target.Id; term.Timing = TermTiming.OnCondition; ChangedTerm(); });
                }), () => TimingOptions(index)));
        });
        private void NumberEntry(string title, double initial, Action<double> accept)
        {
            Entry = initial.ToString("0.##", CultureInfo.InvariantCulture);
            Step(title, () => Choices.Clear(), true);
            _entryAccept = value =>
            {
                if (!double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double n) || double.IsNaN(n) || double.IsInfinity(n)) { ShowError("Enter a valid number."); return; }
                accept(n);
            };
        }
        private void ShowError(string text) { _error = text; Refresh(); }
        private void ChangedTerm() { _agreement.Revise(); ReignActionWording.Render(_agreement); _back.Clear(); ShowReview(); }
        public void ExecuteBack() { if (_back.Count > 0) _back.Pop()(); }
        public void ExecuteCancel() => _cancel();
        public void ExecuteAccept()
        {
            if (!CanAccept) return;
            if (_sightingStep)
            {
                if (_insertSighting(_sightingSubject.Person)) _cancel();
                else ShowError("The question could not be added. Clear your dialogue draft or choose the lord again.");
                return;
            }
            if (_developer)
            {
                try { _accept(ReignActionService.Copy(_agreement)); }
                catch (InvalidOperationException ex) { ShowError(ex.Message); }
                catch (Exception ex)
                {
                    ReignLog.Exception("Applying Dev Mode action", ex);
                    ShowError("The Dev Mode action could not be applied.");
                }
                return;
            }
            var errors = ReignActionService.Preview(_agreement);
            if (errors.Count > 0) { _error = string.Join(" ", errors); Refresh(); return; }
            _agreement.State = AgreementState.Offered;
            _agreement.PlayerAcceptedHash = _agreement.TermsHash();
            _accept(ReignActionService.Copy(_agreement));
        }
    }
}
