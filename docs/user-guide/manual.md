# Reign — The Player's Companion

A practical, illustrated manual for Mount & Blade II: Bannerlord Reign. Source-reviewed November 9, 2026.

## Requirements and resource use

### What you need before playing

Reign is a Windows PC single-player mod with a local companion server. You need a licensed Bannerlord installation compatible with your Reign package, its required native modules and installed dependencies, and the launcher's dedicated **ReignServer WSL** environment. Use a current supported 64-bit Windows installation with WSL 2 and virtualization available. Check the package's supported game version before updating Bannerlord; this guide is not a promise of compatibility with every future release or other mod.

**Reign needs a configured text model for AI dialogue.** In the Control Center, choose a supported hosted service or configure a compatible local model under **Custom OpenAI-compatible API**. Hosted services need internet access and their own account or credentials. The Reign server manages the game connection, campaign data, memory, and model requests.

**Ollama Cloud** is a cloud text option and uses its own cloud account key. See [Provider choices, costs, and privacy](#provider-choices-costs-and-privacy) for key setup and what to do when a reply contains dialogue only.

**New AI images use their own settings.** Choose a supported cloud image provider or a compatible local image route for the relevant image type. **Local Text Based** character portraits use Local Model Desk with Qwen Vision and Qwen Image enabled. Existing bundled or cached images can display with generation disabled.

Provider charges and subscription limits belong to the selected service. More conversations, longer exchanges, events, and new images can use more allowance. Never put an API key into NPC chat; save credentials only in the provider settings intended for them.

![Diagram — Your PC runs Bannerlord, the Reign server, and memory services; dialogue and optional new images use separately configured model routes.](assets/requirements.svg)

### RAM: plan for the game and the server together

**Reign does not have a verified RAM minimum or typical-use range yet.** Use the published base-game requirements below as base-game figures, leave room for the local Reign services, and assess memory pressure during your actual session. A single development session's allocated memory cannot establish a hardware requirement.

| Component | What we can currently say |
|---|---|
| Base Bannerlord, published requirement | The Steam listing gives 6 GB minimum and 8 GB recommended for the base game. These are system requirements, not measured process usage. |
| Reign alongside the game | The local server, database and memory worker need additional resources. Their ordinary and peak usage has not been measured well enough to publish a reliable extra-RAM figure. |
| Your actual session | Campaign age, battle size, settings, other mods and background applications affect memory use. Judge the complete session, including Reign's local services, rather than one process in isolation. |

We will add a typical-use range only after representative measurements during ordinary play, loading, saving and battles. Until then, the base game's figures are identified as base-game figures, and there is no separately certified Reign RAM requirement in this guide.

If you check Task Manager, remember that committed memory is not the same as RAM currently resident in use. Do not count the Windows WSL process and Linux's own memory as two separate copies. If play stutters, inspect actual memory pressure and paging as well as CPU and graphics load.

### Processor, graphics, storage, and connection

| Requirement | Practical guidance |
|---|---|
| CPU | Start with hardware that comfortably runs your intended Bannerlord battles. The published recommended base-game CPUs are Core i5-9600K or Ryzen 5 3600X. Reign adds local simulation and services; no separate Reign minimum CPU has been benchmark-certified. |
| GPU and VRAM | Meet the game/DLC requirements for your chosen settings. The base-game listing recommends GTX 1060 3 GB or Radeon RX 580. Cloud AI generation does not require you to load a large language or image model onto your own GPU, but the game and native portrait rendering still use it. |
| Game storage | Steam lists 60 GB available for base Bannerlord. DLC and other mods can add to this. |
| Reign storage | Keep additional SSD space for the module, shipped portraits, dedicated server environment, database, generated images, saves, backups, and updates. Their size grows with use; a fixed small download size is not the full installed budget. |
| Update and backup headroom | Keep several tens of gigabytes free beyond the installed game as a planning allowance, then monitor actual growth. This is headroom advice, not a measured Reign install-size requirement. A full drive can interrupt saving, database work, or updates. |
| Internet | Required while cloud dialogue or new cloud images are requested. Cloud latency, service outages, and provider limits affect response time even on a fast PC. |
| Local services | Keep the launcher-managed server, database, and memory worker healthy. WSL must have enough memory available; giving all system RAM to the game leaves no room for Reign's services. |

Base-game figures were checked against the [official Steam system requirements](https://store.steampowered.com/app/261550/Mount__Blade_II_Bannerlord/) on November 6, 2026. They do not include Reign or replace the requirements of any DLC you use. Reign-specific RAM measurements remain a follow-up; no new hardware requirement is inferred from a single development snapshot.

## Start here

### How to use this guide

New to Reign? Read **Your first session**, then **Your first conversation**. After that, follow whatever interests you: ordinary adventuring, relationships, running a household, or ruling a kingdom. You do not need a crown to enjoy most social features.

Use the contents to browse, the A–Z index to find a topic, or search in your own words: **wife**, **have a baby**, **NPC won't leave**, **troops expensive**, **letters**, **save warning**, or **become senator**. Search includes the whole manual, not just headings. Clear search to return to your place. Your browser's Find command also works.

This guide describes effects rather than balance formulas. Where the game asks you to choose an amount, duration, price, or setting, read the current terms on screen. An example sentence is a suggestion for what to ask, never a guaranteed answer or a cheat code.

Pictures marked **In-game screenshot** are actual captures supplied by a player. Click a picture to open it at full size. Pictures marked **Layout example** are temporary Reign design references with illustrative people, text, and values. Pictures marked **Diagram** explain a process. Text instructions describe current source behavior where an older reference differs.

> Edition note: This is a guide to the reviewed development checkout, including implemented previews. A Preview notice means native or final release acceptance remains open, or the installed edition may differ. It does not mean every part is broken. See **What is still being verified** for the main areas. This guide itself does not certify the mod's gameplay.

### What Reign changes

Reign adds a remembered social and political world to Bannerlord. NPCs have personalities, interests, relationships, private concerns, and different knowledge. Conversations can lead to genuine agreements and game actions. Letters travel, stories continue, families develop, councils deliberate, and rulers face consequences.

It also changes things outside chat: the calendar is longer, exact NPC relationship scores are hidden, recruitment draws on village population, advanced troops are more expensive, raids leave lasting damage, garrisons and field armies have different burdens, and important world events reach you as news. Arena Overhaul is bundled into the Reign module.

You still play Bannerlord. A description of a gift does not create an item, a boast does not win a battle, and council advice does not automatically issue an order. Real effects depend on the actual people, resources, authority, and game situation.

### Your first session

1. Use the installed Reign launcher and its managed server controls. Start the local server and open the Control Center. Check its health before loading a campaign.
2. In the Bannerlord launcher, enable Reign and the required installed dependencies: Harmony, ButterLib, UIExtenderEx, and Mod Configuration Menu, alongside the required native modules. Use the dependency ordering shown by your installed package. Arena Overhaul belongs to Reign's module; avoid enabling a second standalone copy alongside it.
3. In the Control Center, confirm your selected dialogue provider is configured. Configure image generation separately if you want it. Hosted services still require provider access.
4. Load your campaign. Let Reign finish its preparation screen. If a stage fails, use **Retry**; the preparation records completed work.
5. Approach an available adult NPC and have a short conversation. Press **Alt+P** or use **MCM → Utilities → Open Party Chat** if you want a group conversation. **Alt+M** opens Correspondence from a suitable campaign-map screen.
6. Save with the server running. Pay attention to any Save Sync warning. Keep a matching campaign backup and native save before major changes.

The current launcher-facing local address is **http://127.0.0.1:8089**. Keep the URL selected by your installation; older instructions referring to a standalone Windows server or a different port may be out of date. The server now runs in the DwemerDistro WSL environment, managed by the launcher. Ordinary players do not need to run development commands.

The preparation process connects the native save with Reign's matching history, prepares characters and households, and restores ongoing systems. New campaigns have an opening grace period before the autonomous world becomes busy. An initially quiet world does not mean the mod has failed.

### The controls worth knowing first

| You want to… | Start here |
|---|---|
| Talk to one person | Their Reign conversation/Approach option |
| Talk to your group | Party Chat; **Alt+P** |
| Write or read letters | Correspondence; **Alt+M** |
| Build an explicit conversation action | **Alt+A** in a supported, ready Reign conversation |
| Send a ready chat message or letter | **Enter** or **Numpad Enter** in individual chat, Party Chat, or Correspondence |
| Advance or accept a ready builder step | **Enter** inside the action builder |
| Cancel the action builder | **Escape**; this returns to the conversation |
| Find settings inside Bannerlord | Mod Configuration Menu, usually called **MCM** |
| Change AI providers or back up Reign data | The launcher-opened **Control Center** |
| Meet known local residents | **Visit the homes** in a settlement menu |
| Explore a household | **Explore the keep → Castle Layout** |
| Rule your realm | Designate a capital, then **Enter Rule Mode** |
| Review illustrated memories | **Memory Book** in the quest interface |

These are the bindings in the reviewed source; the guide does not assume that an in-game rebinding control exists. If a key conflicts with another mod or your keyboard layout, the MCM Party Chat and Correspondence utility buttons provide alternatives. For Reign popups, **Enter** or **Numpad Enter** accepts an enabled affirmative choice and **Escape** normally cancels or acknowledges. Read the choice before pressing it, especially for arrests, payments, and lethal decisions. A key can operate the current popup rather than the screen underneath it.

## Your first conversation

### Approach, speak, and listen

Open an eligible person's Reign conversation. Select **Approach** to invite them to speak first, or start typing to make the first move yourself. NPC-initiated events can open with the NPC speaking. Speak naturally and be specific. “Could you tell me about your work?” is a useful first question. You can ask about their interests, recent events they might know, your relationship, or a practical request.

Use **Enter** or **Numpad Enter** to send a ready message. **Alt+A** opens the action builder when this conversation has an eligible participant and is not busy. **Escape** first backs out of a supported open image or outfit layer, or closes the conversation when no protected decision is in the way. A pregnancy choice has its own controls; do not assume Escape answers it.

NPCs can refuse, negotiate, misunderstand, conceal something, or ask for clarification. Their rank, duties, personality, relationship with you, and the people present matter. An adult civilian and a reigning monarch do not have the same authority.

Reopening a recent conversation can restore it silently instead of producing another greeting. An unfinished reply may still be running; reopening is not a reason to send the same request again. If you see a clear failure with a retry control, use that control and inspect the result.

![In-game screenshot — Individual Chat with Istiona the Thorn: portraits identify the speakers, the transcript shows their exchange, and the writing area and Send control are below.](assets/individual-chat.png)

Look for the writing area, the person you are addressing, and any action or pending-agreement controls. The current screen also has **Look at them** and **View** features described under Pictures and appearance.

### Asking for a real action

For an explicit mechanical request, press **Alt+A** in a supported, ready Reign conversation to open the action selector. Its builder starts with **I would like you…** for the other person to act or **I wish to…** for your own offer. Choose the person, action, target, and requested terms. Review the resulting sentence before sending it with your speech.

Inside the builder, **Enter** advances a text-entry step or accepts the completed action when its accept control is ready. **Escape** cancels the builder and returns to chat. Inserting the sentence does not send it: use the chat's **Send** button, **Enter**, or **Numpad Enter** after reviewing the full message. **Alt+A** is unavailable while the conversation is busy or has no eligible action participant.

The available choices depend on the person and situation. You may see **Give…**, **Go to…**, **Support…**, **Government decisions…**, **Court and intelligence…**, **Party and military orders…**, **Diplomacy…**, **Clan and kingdom…**, or **Personal requests…**. Search inside the builder if you know what you want.

The attached action sentence is kept as one meaningful unit. Editing the surrounding speech is different from changing the action's terms. If you change the agreement, review the new version and obtain fresh acceptance. A counteroffer is a new set of terms, not acceptance of the earlier offer.

In the focused message editor, **Ctrl+A** selects all, **Ctrl+C** copies, **Ctrl+X** cuts, and **Ctrl+V** pastes. **Backspace/Delete** remove selected text; their **Ctrl** variants delete by word. An attached action keeps its protected boundaries. Copying ordinary sentence text does not supply fresh agreement—use **Alt+A** to build the actual action again where needed.

> Try this: offer a small, affordable gift to a willing person using **I wish to… → Give…**. Name the actual item or gold amount. Check your inventory or money afterward. This teaches the difference between discussing a gift and completing one.

![Diagram — A real agreement passes from a clear proposal to acceptance, game checks, and an observed result.](assets/action-flow.svg)

### Agreement is the beginning, not the result

After a request, distinguish three things: what you asked, what the NPC accepted, and what actually happened. A journey can be accepted but still take time. A transfer can be blocked by ownership, missing funds, distance, captivity, a changed target, or another active duty. An unsupported request cannot become real merely because the reply sounds enthusiastic.

Check the action status and the native result: did the gold move, did the item change hands, did the party leave, did the treaty appear? A failure message is useful information. Correct the stated problem before trying again; repeatedly asking does not grant authority or multiply resources.

Ordinary roleplay can still matter to relationships and memories. Treating someone kindly, insulting them, making a serious promise, or betraying trust can have social consequences even when no inventory transfer occurs.

### Terms, conditions, and ongoing agreements

The action builder (**Alt+A**) can describe supported future timing, conditions, repeated payments, and exchanges with more than one term. Read who acts first, what triggers the next step, and what is still owed. “Give me this now and I will pay later” is different from an immediate exchange.

Only the agreed revision binds the participants. Countering an amount, recipient, location, or date needs fresh acceptance. A pending, waiting, failed, cancelled, or recovery-required agreement is not completed work. Use its supported revise or cancel route and inspect any terms already fulfilled; cancellation does not imply that history or a real transfer is undone.

Do not assume every conceivable condition is supported. The builder's actual choices and validation determine what the installed edition can do.

### What you can ask people to do

Supported action families include giving or trading gold, possessions, equipped gear, troops, prisoners, workshops, land, and ships where applicable; following, guiding, traveling, waiting, and patrolling; party and army orders; mercenary service, clan or kingdom membership; court and intelligence work; diplomacy; political support; meetings; and personal experiences.

Each has its own restrictions. Someone cannot give away another person's workshop, command an army they do not lead, or promise a government's vote on everyone else's behalf. A ruler's request and a peer's request are different. Ask the actual decision-maker and keep the purpose and terms clear.

If a guide agrees to **Show the way**, follow them in the scene. Their agreement does not teleport you to the destination. If you leave them behind, the task can remain waiting or require recovery.

Open the [Action sentence system](#action-sentence-system) chapter for the full action list, timing, and when each choice appears.

## Action sentence system

### Build and send an action sentence

Open a supported Reign conversation with an eligible adult and press **Alt+A** once it is ready. Individual Chat, Party Chat, Correspondence, social events, the tavern house, supported court audiences, Royal Council, and a selected War Council messenger can host the builder. Select the actual participant. In Correspondence, **Alt+M** opens the inbox from the campaign map.

1. Choose **I would like you…** to ask the other person to act, or **I wish to…** to offer or declare an action of your own.
2. Choose the action, then fill in the people, destination, quantity, or other terms. Use the builder's search for a named action or target.
3. Review the sentence. Use **Back** to change a choice. **Enter** advances an entry or accepts a ready draft, and **Escape** closes the builder.
4. **Accept** inserts the protected sentence in your message. Review any ordinary speech around it and then use the host's **Send** control. In Individual Chat, Party Chat, and Correspondence, **Enter** or **Numpad Enter** also sends a ready message.
5. Read the answer and check the outcome. An offer may be refused or countered. A counteroffer changes the terms and needs fresh approval. Look for the actual transfer, arrival, report, or other effect.

The lists below group actions by purpose. They include menu choices, offers that arrive through events, and follow-up controls. A choice can depend on the opening direction, eligible people and assets, current duties, location, authority, and feature settings. The chosen conversation may have further restrictions. Each row explains the situation and the choices or result. Some names in search may vary with the direction of the sentence.

Use **Review offer from…** when an NPC has made an actionable offer. Inspect its exact terms before accepting or choosing **Decline this offer**. To counter, change the term in review and send the revised sentence. To stop a running order, use its cancellation route. The protected sentence is one attached action. Reopen it through **Alt+A** to edit the draft, or remove it as a unit. Plain copied text carries no attached terms. Once focus returns to chat, pressing **Enter** can send the message.

The builder shows categories with choices available in the current conversation and direction. If a category or action is missing, check who acts, whom you addressed, whether they are free to act, and whether the feature and target are available. Some offers appear only when an event raises them. Try the exact action name in the builder's search.

### Bargains and timing

A gift or request can end after one complete term. To negotiate an exchange, choose **and I will give…** or **and you will give…** in review. **Add another action…** combines compatible actions, and **Edit a term or its timing…** changes a selected term. A marriage proposal limits the consideration to the supported marriage assets.

Where the term allows it, choose execution as soon as delivery and the bargain allow, after a number of days, on arrival at a settlement, on release of a prisoner, on ownership of a settlement, or on peace or war with a named realm. Installments repeat the displayed amount at the chosen interval. Read the total before agreeing. Payment can be made in advance or after verified fulfillment where the builder offers that choice.

Remote terms can take time to deliver. Authority, stock, funds, and world state are checked before execution. [Rebellion declarations](#rebellions-and-internal-politics) and public pregnancy disclosures have their own immediate player declaration flow. For a negotiated action, check both consent and fulfillment.

Eligible immediate terms agreed face to face can start in the same meeting. A letter follows its courier schedule. Future dates, conditions, and reservations still apply. A package can reserve a named captive or guest while an eligible transfer is pending. Check the recorded state of each term before offering the same person in another deal.

### Gifts and exchanges

Open **Give…** or use a give option in bargain review. The person supplying the term must own or lawfully control the selected asset. These actions can be gifts or pieces of a larger exchange.

| Action | When and how to use it |
|---|---|
| **Give gold** | Choose the payer, recipient, and amount. The payer must be able to fund the transfer. |
| **Give an item** | Choose the owned item, exact variant or eligible equipment slot, and quantity where applicable. |
| **Give troops** | Choose the troop type and number from an eligible roster. Check the parties and their available troops. |
| **Give prisoners** | Select captives in the giver's lawful custody. Transfer to the recipient's separate party or, for a named prisoner, to an authorized dungeon when the recipient is present there. The agreed destination must still qualify at delivery. |
| **Give land** | Select an eligible town or castle the giver can lawfully transfer. The transaction changes its ownership. |
| **Give a workshop** | Select a workshop owned by the giver. The recipient must qualify to take it over. |
| **Give a ship** | Select an eligible owned ship in a campaign that supports ships. Check transfer restrictions and location. |

### Personal and family actions

Use an eligible conversation with the people concerned. An NPC's personal offer can surface through its own interaction, with a review step for the agreed terms.

| Action | When and how to use it |
|---|---|
| **Leave your spouse by letter** | Under **I would like you…**, ask a married adult NPC to send their current spouse a private separation notice. If agreed, it ends that marriage and can badly damage relations with the spouse's clan. The letter is the notice produced by the action. |
| **Expose their concealed pregnancy** | Use **I wish to…** as the only action in the draft when your character has the required verified knowledge. Choose the confirmed case and whether to name the known father. |
| **Arrange a private visit** | In **Visit the Madam**, press **Alt+A** and select **I wish to arrange a private visit…**. Choose available adults and their agreed prices, then review the exact cast and total before confirming the visit. |
| **Share this personal experience** | Review an NPC's current personal-story offer when that event presents it. Acceptance applies to that specific offer. |
| **Take personal leave** | When the NPC offers personal leave, review their proposed departure and time away before agreeing. |
| **Summon a subordinate for a meeting** | Ask a qualifying clan leader or ruler to summon their subordinate. Select the person, place, reason, and stay. Review the quoted arrival and any army release. |
| **Change an agreed meeting** | In a conversation eligible to control the live meeting, select it and agree to the new place and duration. The arrival time is recalculated. |
| **Cancel an agreed meeting** | Choose the current meeting and agree to cancel. Reign releases the movement commitments made for that meeting. |
| **Join my party as a permanent companion** | Ask an eligible known resident. Agree the exact payment, if any, and check companion capacity. Soldiers need duty release first. |
| **Release resident from duty** | Ask the eligible commander or home-owning clan leader to release the named military resident before recruitment. |
| **Join my party as a temporary guest** | Agree in person with an eligible foreign noble or known resident. Set the purpose, fixed or open-ended stay, and any payment or army exit terms shown. |
| **Extend your stay in my party** | Ask a live guest who is still in your main party. Agree the revised term and relevant payment. |
| **Leave my party** | End the specific live guest agreement. The noble begins the return to their home party or other eligible destination. |
| **Accept the risks of fighting your own faction** | Ask a current guest under **I would like you…** when they face this risk. Fighting their own faction can replace them in their old role, banish them, and move them into your clan. |

### Marriage actions and wedding choices

Open the exact offer through **View marriage offer** or address the issuing clan leader through **Alt+A**. The dedicated wedding choices appear only with a relevant offer or ceremony. See [Arranged marriage offers and cultural weddings](#arranged-marriage-offers-and-cultural-weddings) for the delivery window, town visit, and settlement sequence.

| Action | When and how to use it |
|---|---|
| **Propose an arranged marriage** | Choose an eligible leader, select your clan's prospect and theirs, and review the exact consideration before sending. |
| **Release a captive** | In marriage bargain review, select a captive held by the side providing that term. The person goes free when the marriage settles. |
| **Ask the prospective spouse to call off the wedding** | During the exact active ceremony, ask an eligible prospective spouse directly. The decision belongs to that person. |
| **Marriage alliance** | Use the marriage action with the exact eligible consenting couple. In personal conversation this binds the actual participants. Clan offers for relatives use the dedicated proposal route. |

For an incoming offer choose **Accept this marriage proposal**, **Refuse this marriage proposal**, or **Request a meeting with…** when offered. Select a safe town for the meeting and confirm the response to the issuing leader. Once the agreement is ready to book, the applicable choice is **Marry now** or **Hold a ceremony**. The ceremony also offers **Withdraw from my wedding…** for a participating player who chooses to end it.

### Arrests and direct conflict

Address the accused for the arrest actions. Choose **I wish to…** to prepare an arrest, release a person, or rescind the case. A prepared arrest can lead to explicit confirmation, surrender, a duel, or a fight. See [Arrests, confirmation, and custody](#arrests-accusation-confirmation-and-custody).

| Action | When and how to use it |
|---|---|
| **Duel me** | Ask the current NPC to fight or spar. Choose Practice, Training Together, Honor, or Lethal. The prompt explains the mode before you enter the scene. |
| **Prepare arrest** | Use **I wish to…** with the accused present. Enter the accusation, category, and severity. Confirm through the next arrest step. |
| **Release a prisoner to me** | Ask the present captor to free a named prisoner. After agreement, leave the conversation and choose whether to speak to the freed person. They can accept a 15-day visit or go their own way. |
| **Release arrested character** | As the player, select an applicable arrest case in custody. Release the person while leaving the accusation on record. |
| **Rescind arrest accusation** | As the player, select the case to withdraw. Custody ends if that case is what holds the person. |
| **Attack your party** | Use **I wish to…** after the accused refuses surrender in the prepared arrest. Select the case and eligible current party. |
| **Attack my party** | Ask a party leader to attack the player's party where the game permits the conflict. |
| **Surrender to me** | Ask a free adult NPC in the same settlement or in your party to surrender personally when combat or siege restrictions allow. In an active encounter, the opposing party leader can surrender under the encounter's rules. Check whether the hero actually entered custody. |
| **Leave me alone** | Ask the actor to stop pursuing or threatening your party. This affects the current behavior. |
| **Kill character** | Choose the living character targeted by the execution and review who will carry it out. The game excludes the player character and can block execution through campaign protections. |

### Following and guiding

These requests use the available scene or campaign context. A guide leads the way in the world and waits for observed arrival.

| Action | When and how to use it |
|---|---|
| **Follow** | Ask an eligible actor to follow a person present in the scene or to follow the specified party on the campaign map. |
| **Stop following** | Ask the actor to end their current scene follow or campaign escort. |
| **Show the way** | Select a present person or recognized passage. Walk with the guide and allow them to register your arrival. |

### Party and military orders

Use **Party and military orders…** with the eligible commander, including via the War Council's messenger or a supported conversation. An order is supervised over campaign time. Check the chosen objective, targets, food, troops, army authority, and safe route. These orders command eligible NPC parties. Your main party can be an escort target, while you retain control of its movement. Identical objectives with alternate labels share a row. Attack settlement and Capture settlement plan have their own choices.

| Action | When and how to use it |
|---|---|
| **Issue campaign order** | Build a supervised order with a single objective or combine stages. Set each stage's target and requirements, then confirm with the commander. |
| **Revise campaign order** | Choose the active order and agree the new objective, destination, area, or timing. The same order keeps its history. |
| **Cancel campaign order** | Choose the active order and agree to stop it. Its previous accomplishments remain recorded. |
| **Create party** | Ask an eligible lord without a party to establish one. Creation still depends on authority, local troops and funding. |
| **Go to** | Choose the town, castle, or village and have the commander travel there. |
| **Hold position** | Enter the campaign-map position to hold and confirm the coordinates before dispatch. |
| **Wait near settlement** | Pick the area and waiting time. The party waits under the order's safety rules. |
| **Patrol around settlement** | Choose a center and patrol duration. Use for a bounded local patrol. |
| **Scout report** | Select the settlement and time to scout. Read the report when the scout observes the area. |
| **Escort** | Choose the party to accompany and the duration. This can include the player's party as the target where eligible. |
| **Recruit and recover** | Set a troop goal and food goal where offered. Choose a supply location or let the commander find an eligible one. |
| **Form army** | Select the gathering area and intended strength where offered. The commander needs authority, influence, and eligible contributors. |
| **Join army** | Choose an active army the commander is eligible to join. |
| **Leave army** | Ask a commander currently serving in an army to detach with the required consent and authority. |
| **Disband army** | Ask an authorized commander to disband the army they lead. |
| **Raid village** | Select a hostile village and issue the raid order. Review the relationship and war consequences. |
| **Besiege settlement** | Choose a hostile town or castle. The force must be able to reach and prosecute the siege. |
| **Attack settlement** | Choose a hostile village to raid or a hostile fortification to besiege. The target type determines the order. |
| **Capture settlement plan** | Choose a hostile fortification and the relevant force goals. Use this for the capture plan and review its required stages and supplies. |
| **Defend** | Choose a settlement and how long the commander should defend it. |
| **Relieve siege** | Choose an eligible besieged settlement and send a suitable force to relieve it. |
| **Hunt enemy parties** | Set a bounded period to hunt eligible enemies in the applicable campaign area. |
| **Attack party** | Select the exact enemy party. The commander must have a party and authority to engage it. |
| **Withdraw** | Order the party to disengage or move toward an eligible withdrawal point. |
| **Return home** | Send the party back to its eligible home or a named destination where the order permits it. |

### Clan and kingdom actions

Start with the party who can perform the action. Clan changes, service and accords require the relevant authority, an eligible counterpart and the terms the game accepts.

| Action | When and how to use it |
|---|---|
| **Hire me as a mercenary** | Ask an authorized ruler to hire your clan. Select the kingdom and review the terms of service. |
| **Release me from mercenary service** | Ask the responsible ruler to end your clan's current mercenary service. |
| **Accept my oath of vassalage** | Ask the eligible ruler to accept your clan as a vassal. Review the kingdom and any agreed terms. |
| **Release me from vassalage** | Ask the responsible ruler to release your clan from its current oath. |
| **Join clan** | Choose the eligible receiving clan whose leader is the counterpart. This moves the person selected to act into that clan. |
| **Leave clan** | Ask or offer to leave the actor's current clan when the native rules permit the change. |
| **Join kingdom** | Choose the joining clan and eligible ruler's kingdom. The action changes clan allegiance. |
| **Leave kingdom** | Choose the actor's clan when it can leave its kingdom under the current rules. |
| **Hire mercenary clan** | Arrange another clan's service with its leader and the hiring ruler. Select the clan and the hiring kingdom, then check the service terms. |
| **Create clan accord** | As a qualifying ruler, ask a willing noble to establish an available type of accord with their clan. |
| **Cancel clan accord** | Select the exact active accord and confirm ending it. Its benefits end. See [Clan Accords](#clan-accords) for cancellation and relationship effects. |

### Rebellions and internal politics

Use the actual claimant, clan leader, ruler, or member involved. A pledge, an active rebellion and a completed political settlement are separate states. See [Rebellion and civil war](#rebellion-and-civil-war).

| Action | When and how to use it |
|---|---|
| **Declare rebellion against your rule** | As clan leader, address your ruler and use **I wish to…** in a draft of its own. Select the realm and your claimant clan. Seek any pledges before declaring. |
| **Support me when I declare rebellion** | Seek an eligible clan leader's pledge before declaring. Name the challenged ruler. Their allegiance changes only if that rebellion begins. |
| **Recruit lord to rebellion** | Ask the addressed lord to commit their clan to your active rebellion. |
| **Join rebellion** | Use the player's side with the eligible NPC rebel leader to join their active movement. |
| **Surrender rebellion** | An eligible participant surrenders the named active conflict. Review the exact movement and the resulting state. |
| **Resolve civil war** | Use the rebel and parent rulers to agree a negotiated end to their active civil war with recognition of rebel independence. The surrender action handles capitulation. |
| **Consent government reduction** | Seek consent for the ruler's next reduction. A leader can speak for their clan. A clanless notable speaks for themself. See [Government hearings and decisions](#government-hearings-and-decisions) for the separate reduction step. |
| **Install ruling clan** | Select the qualifying claimant clan after an internal challenge with the authority to install it. |
| **Support claimant** | Record support for the named claimant clan or pretender in the relevant kingdom. |
| **Encourage clan defection** | Name the clan and destination realm when the eligible parties can agree to its transfer. |
| **Exile clan** | Select the affected clan under the realm authority that can expel it. |
| **Restore exiled clan** | Select an eligible exiled or independent clan and the realm restoring it. |
| **Mediate clan dispute** | Identify the clans in the dispute. An agreed mediation becomes a recorded political obligation or outcome. |

### Realm diplomacy

Open **Diplomacy…** with the ruler who can act for the realm. Most bargains also require the other participating ruler. The authority rules for a declaration, treaty breach, promise, or support for an active rebellion depend on that particular action. Choose the actual realms and check the completed treaty, transfer, or decision. Some actions record a commitment to fulfill later.

| Action | When and how to use it |
|---|---|
| **Declare war** | Select the foreign realm and give a reason. The acting ruler must have authority to declare war for their own realm. |
| **Back rebellion** | Use the sponsoring ruler and participating rebel leader in an active civil war. Name the movement and parent realm. The sponsor enters war with the parent. |
| **Make peace** | Use eligible opposing rulers to end their existing war on ordinary peace terms. |
| **Offer tribute peace** | Set the daily tribute and duration for peace. Check which realm pays before sending. |
| **Record promise** | The acting ruler records a promise, the other realm, and the reason for future memory and obligations. |
| **Demand reparations peace** | Set the gold or tribute the other realm would pay for peace. |
| **Demand settlement peace** | Select the enemy towns or castles to be surrendered for peace. |
| **Demand surrender peace** | Review the capitulation package with holdings, reparations or tribute. A defeated realm can lose its remaining land. |
| **Sign trade agreement** | Set the trading parties and duration. Check the native agreement and Reign's treaty record after acceptance. |
| **Sign non-aggression pact** | Agree a duration of restraint from attacks, raids, and hostile support. |
| **Sign alliance** | Use the participating rulers and set the alliance term. Check that the game records the alliance. |
| **Sign defensive pact** | Set a term of defensive support between the named realms. |
| **Break treaty** | Use the acting ruler, name the other kingdom, and review the treaty breach and affected native ties. |
| **Exchange prisoners** | Choose opposing realms with eligible noble captives. Both sides release captives under the agreed terms. |
| **Ransom package** | Agree the gold and the named captive nobles. Reign checks actual releases before paying and reports the custody changes it could verify. |
| **Hostage guarantee** | Record an eligible diplomatic security obligation. Check the exact terms before treating anyone as transferred. |
| **War indemnity** | Set the gold one kingdom pays the other for the war obligation. |
| **Recognize conquest** | Have the eligible realm formally recognize another's conquest or claim. |
| **Return occupied settlement** | Select the occupied town or castle the acting realm currently holds and can return. |
| **Demilitarized border** | Set the term for border restraint against raids or sieges. |
| **Caravan protection agreement** | Set a period for the two kingdoms to protect each other's caravans. |
| **Supply agreement** | Name the eligible resource or support, amount, and recipient realm. Check the recorded obligation and later delivery. |
| **Loan or subsidy** | Agree the amount, payer, and receiving realm. Check whether the terms record a debt or a subsidy. |
| **Pay to stay neutral** | Specify the payment and period for the recipient realm to stay out of the dispute. |
| **Pay to join war** | Name the third realm and compensation. The receiving ruler must be able to enter that war. |
| **Guarantee independence** | Set the term of an eligible pledge to defend another realm's independence. |
| **Protectorate or vassalage** | Record the participating kingdoms' protectorate or dependency terms. |
| **Diplomatic package** | Combine compatible sovereign terms such as gold, captives, settlements, and peace. Review the exact package and available assets. |

### Government support and petitions

Use **Support…** with an eligible filer, member, sponsor, or other person who can supply the particular commitment. The controls resolve a real government, current party, petition revision, proposal or election. Supporting one step gives the commitment for that step.

| Action | When and how to use it |
|---|---|
| **Join political party** | Choose an eligible party for the actor's political membership. |
| **Back a party platform** | Choose the party and period of support for its platform. |
| **Support a proposal** | Choose the active government matter and the exact vote option the member should support. |
| **Support a party nomination** | Choose the nomination petition and party route. The builder binds the current revision and party selection. |
| **Endorse a petition** | Ask the eligible person to endorse the current petition. The exact revision matters. |
| **Sponsor a petition** | Choose the current petition draft and seek the eligible sponsor's support for that revision. |
| **Seek party adoption of a petition** | Choose the petition and obtain adoption through the applicable party route before presentation. |
| **Present an adopted petition** | Use the eligible presenter to submit the adopted petition to the appropriate government. |
| **Consent to transfer a civic mandate** | Choose the eligible mandate petition and secure the exact participant's consent. |
| **Nominate a party speaker** | Select an eligible party candidate in the current speaker election. |
| **Vote for a party speaker** | Choose the eligible candidate in the current speaker ballot. |

A petition selector can offer **Prepare a new petition…**. Choose the realm and proposal, then use **Save and submit for sponsorship**. Follow the petition's later endorsement, adoption, or presentation steps where required.

### Government hearings and decisions

Open **Government decisions…** with the person authorized for the exact hearing, decision, or contribution. A recommendation and a vote have separate effects. See [Government and political participation](#government-and-political-participation).

| Action | When and how to use it |
|---|---|
| **Recommend an outcome** | The ruler selects a hearing and recommends a specific option. Members still cast their ballots. |
| **Introduce a government proposal** | Choose the government and an available policy, fief review, or clan-expulsion proposal. It enters the hearing process. |
| **Supply a government resolution** | Choose the active resolution and quantity of eligible goods from the acting character's travelling party inventory. |
| **Sponsor a petition** | Select the pending government business entry. This is the docket sponsorship route. The separate Support menu uses the petition draft and its current revision. |
| **Postpone a hearing** | Choose an eligible hearing with its permitted recess available. |
| **Reconvene a hearing** | Choose the postponed hearing when it can reopen. |
| **Call a government vote** | Choose the hearing when the responsible official can call its actual member vote. |
| **Decide a government hearing** | Choose the recorded option after the vote and applicable reconsideration period. Explicitly review an override if permitted. |
| **Grant more governing authority** | Select the eligible kingdom and approve an increase in its government's authority. |
| **Reduce governing authority** | Select the eligible kingdom and the reduction route. A forced reduction is a separate explicit choice where allowed. |
| **Fulfill a government resolution** | Select an active resolution and an available route. Any agreed reward waits for recorded fulfillment. |
| **Decline a government resolution** | Choose the pending resolution and decline under the current decision rules. |

### Court offices and ambassadors

Use **Court and intelligence…** with the consenting NPC and the relevant royal authority. Appointments depend on the office, the person's availability, current duties and court access.

| Action | When and how to use it |
|---|---|
| **Serve as a court officer** | Select Steward, Economic Advisor, Foreign Advisor, Marshal or Spymaster for an eligible person. |
| **Leave your court office** | Ask the current officer to end their appointment. An active Spymaster can have outstanding work that blocks departure. |
| **Serve as ambassador** | Choose another active kingdom and either public information or improving relations. The posting is fulfilled on arrival. |
| **Return from your ambassador posting** | Ask the current envoy to return from an active posting. |
| **Change your ambassador mission** | Choose public information or improving relations for the envoy's current posting. |
| **Serve as Chancellor** | Agree the active-day salary with an eligible NPC. A new appointment begins inactive. |
| **Relinquish the Chancellorship** | Ask your current Chancellor to end the existing appointment through its court procedure. |
| **Change your Chancellor duties** | Ask your current Chancellor to take active or inactive duties from the next day, subject to salary and court conditions. Emergency and handoff coverage have their own rules. |
| **Serve as regent** | Legacy appointment entry. It uses royal court eligibility. For current court duties use the Chancellor route. |
| **Relinquish the regency** | Legacy departure entry that requires an active assignment. Current courts use Chancellor duties. |

### Spymaster missions

Use **Court and intelligence…** with your appointed Spymaster while the service has capacity. Choose the exact target and maximum operation cost. The ruler's available funds must cover the operation. Dispatch, detection, and success are recorded separately. Payment promised for success waits for the recorded result. A rumor is a reported claim. A reputation is an established label. Select the record you want to address.

| Action | When and how to use it |
|---|---|
| **Gather settlement intelligence** | Choose an eligible settlement for an intelligence report. |
| **Conduct a counterintelligence sweep** | Choose the settlement to check for covert interference. |
| **Investigate a person's skills** | Choose the person whose abilities you want assessed. |
| **Investigate a person's relationships** | Choose the person whose social ties you want investigated. |
| **Investigate rumors about a person** | Choose the person and await the report on their rumors. |
| **Disrupt a settlement's food supply** | Select the eligible settlement to target with food disruption. |
| **Disrupt construction** | Select the settlement whose construction you want to impede. |
| **Disrupt security** | Select the settlement whose security you want to undermine. |
| **Disrupt loyalty** | Select the settlement whose loyalty you want to weaken. |
| **Attempt to assassinate a governor** | Select the settlement with the eligible governor. Review the cost and risks of a lethal operation. |
| **Attempt to assassinate a person** | Select an eligible living adult target. Review the cost and risks before dispatch. |
| **Mitigate a rumor about me** | Select the specific rumor about your character to counter. |
| **Mitigate my reputation** | Choose the specific reputation on your character's record to mitigate. |
| **Mitigate a rumor about a person** | Choose the person and the exact rumor to counter. |
| **Mitigate a person's reputation** | Choose the person and the exact reputation to mitigate. |
| **Promote a positive reputation** | Choose a person and enter the exact favorable statement to circulate. |
| **Circulate a harmful rumor** | Choose a person and enter the exact damaging claim to spread. |
| **Circulate a severe reputation** | Choose a person and enter the exact severe allegation to circulate. |

### Follow-up controls and older action entries

The action system keeps separate entries for follow-up controls and older adapters. Follow-ups appear in their case or report flow. For the older transfer entries, the current conversation route is **Give…**.

| Action | When and how to use it |
|---|---|
| **Confirm arrest** | Use the explicit follow-up after preparing a case. This step checks current custody and surrender eligibility. |
| **Respond to order report** | Use an urgent commander report to continue, adapt, hold, withdraw, or cancel the named order. |
| **Resolve rebellion pledge** | The secret preparation flow records a pledge, refusal, or report when the relevant decision occurs. |
| **Resolve rebellion summons** | The delivered summons flow records the player's response and the ruler's verdict. |
| **Older trade package** | Use **Give…** and add the other side's terms for a compound barter in conversation. |
| **Older gold transfer entries** | Use **Give gold** with the correct payer, recipient, and amount. |
| **Older item transfer entry** | Use **Give an item** with the exact item and quantity. |
| **Older workshop transfer entry** | Use **Give a workshop** for an eligible owned workshop. |
| **Older prisoner transfer entry** | Use **Give prisoners** for custody transfer, or the relevant release, exchange, or ransom action. |

The earlier Temporary Truce and Trade Embargo entries are retired. Use a supported non-aggression or trade agreement where it fits. Scene following uses **Follow**. Developer console and test commands have their own catalog and authority.

## Getting to know people

### Personalities, interests, and private concerns

Characters have lasting personalities rather than a fresh personality each time you open chat. They can have hobbies, hopes, fears, values, attachments, a public manner, and private concerns. Compassion, honor, loyalty, responsibility, courage, judgment, and social boldness help shape their choices. Boldness in conversation does not necessarily mean courage in battle.

Newer campaigns use richer authored backgrounds and stronger individual interests. Older campaigns retain their established profiles instead of silently replacing everyone's life story. Interests give you subjects to explore; they do not guarantee that every conversation will return to the same hobby or that an interest grants a mechanical skill.

Personality can develop through meaningful experiences over time. Repeating the same compliment in one sitting is not a reliable way to rewrite someone's beliefs.

### What NPCs know, believe, and keep secret

Reign separates actual world events from what each person has learned. A participant may know a battle immediately, while a distant court hears about it later. A private conversation is not automatically public. Someone may know your name or deeds without recognizing your face.

An NPC can repeat a mistaken report or deliberately lie. You can ask who told them, challenge a claim, or provide evidence. Persuasive speech can affect belief without changing what really happened. Conflicting accounts are not automatically a continuity bug.

Memory follows participants and context. People can recall shared conversation, commitments, important events, and experiences. They should not inherit the private contents of an unrelated person's conversation simply because they live in the same town.

![Diagram — An event, a witness's knowledge, a traveling report, and a rumor are separate things.](assets/knowledge.svg)

### Relationships, visible status, and skills

Relationships are directional: you may like a person more than they like you. Time together, compatible personalities, conversation, shared obligations, and major actions can change that relationship. A lasting favor or betrayal can matter beyond one exchange.

Reign hides exact NPC relationship scores throughout much of Bannerlord's interface. Read behavior, known history, and social clues rather than treating everyone as a visible score. **Reveal All Character Relationships** in MCM is an optional cheat. Skills remain visible in their normal mechanical interfaces.

Clothing, equipment, holdings, reputation, and visible position affect how others perceive you. NPCs do not automatically know the exact amount in your purse. Dressing like a courtier and possessing a courtier's actual power are different things.

### Added nobles and wanderers

Reign adds landless noble households to deepen local courts and expands the world of persistent characters. A landless court household is not automatically a field army; acquiring land can change its opportunities. Younger family members, local residents, and wandering adults serve different roles.

Wanderers have individual identities and culture-appropriate backgrounds. Recruitment and companion limits still matter. Once someone is a persistent Reign character, their established identity and conversation history should not be treated as a disposable tavern extra.

Eligible notables and encountered residents can use supported recruitment routes too. A recruited notable's former service and workshop dialogue need to follow their real current status; a former job does not grant you ownership of the town's business. Use an actual workshop-transfer agreement for a change of ownership.

With **War Sails**, the Nord towns and castles have 13 additional tier-one court households and 78 authored nobles, with family ties, biographies, and shared portraits. Start a **new campaign** to meet these households. Their clans can gain rank normally. The content is installed and broader new-campaign acceptance is still open.

## Group chat, letters, and everyday communication

### Party Chat and private audiences

Press **Alt+P** or use **MCM → Utilities → Open Party Chat**, select the people you want, then send your contribution to that audience. **Enter** or **Numpad Enter** sends a ready contribution. **Alt+A** opens the action builder for eligible selected participants. **Escape** closes an open image/portrait layer first or leaves Party Chat. **All** selects the available group and **Clear** clears selection. Eligible people depend on your party and safe location; availability is not permission to speak to someone across the world.

Replies come from individuals, and later speakers can respond to earlier contributions. Each person speaks for themselves. Supported private or whisper conversations have a narrower audience than the whole group. Check the selected recipients before sharing something sensitive; merely being listed in a directory should not make someone a participant in a private Homes conversation.

Changing a group can create a different conversation context. Where **Continue** is available, it resumes a retained group only when the original members and location are still eligible. A remembered transcript is not proof that an absent person has returned.

![Layout example — Party Chat: use the character roster to choose who participates, then read the shared exchange.](assets/party-chat.png)

### Travel banter

Named adults actually traveling in your main party may talk among themselves in a small map window. Waiting in place does not start travel banter. Prisoners are not conversational party members for this feature.

You can move the window by its title bar, resize it with the corner grip, and minimize it. Its dialogue control lets you join the selected speakers in Party Chat. Joining continues the exchange instead of asking the AI to invent a second opening. If the original speakers are unavailable, an old transcript may remain readable without becoming a live conversation.

Window position and size are local interface preferences. They are separate from your campaign's memories and relationships.

![In-game screenshot — Party banter on the campaign map. Minimize is at the panel’s upper right; the speech-bubble control for joining is at its lower right.](assets/travel-banter.png)

Here Niasen and Hularan are talking while accompanying the party. Scroll within the panel to read more of the exchange. The map happens to be paused in this picture; the banter window does not itself control campaign time.

### Correspondence: sending and receiving letters

Press **Alt+M** from a suitable campaign-map screen, or use **MCM → Utilities → Open Correspondence**. Choose a known living contact, read the thread, and write your message. **Enter** or **Numpad Enter** sends a ready letter; **Escape** closes the screen. **Alt+A** opens the action builder for an eligible selected correspondent when it is not busy.

The shortcut may wait for a suitable screen; do not expect it to open over a battle, inventory, native conversation, save/load dialog, or another blocking interface. The list can also surface commanders who send order reports. A sent letter first travels, then arrives, then can be marked read. A reply has its own journey.

Letters are faster in the revised system than in older editions, but they are not instant long-distance chat. Nearby letters arrive sooner than distant ones. Delivery-time and unsolicited-letter frequency adjustments live in the Control Center's Options. Changes affect future dispatches rather than rewriting a letter already in transit.

Characters can write first, including an eligible introduction. You do not have to start every relationship by finding its owner in a keep. An introduction is delivered before the new correspondent becomes an ordinary contact. As your reputation grows, people from other houses may reach out and invite you to become acquainted. In the screenshot below, Leonilla mentions Michael’s tournament successes before welcoming a visit. Treat the invitation as an opening to meet or reply, rather than a guaranteed alliance or romance.

![In-game screenshot — Correspondence: Leonilla invites Michael to become acquainted after hearing of his tournament successes. Contacts and letter states are on the left; the letter and reply area are on the right.](assets/correspondence.png)

> If a reply seems late, check whether the outgoing letter has arrived and allow campaign time to pass. Repeatedly sending the same question creates more correspondence, not a faster courier.

An arranged marriage proposal can arrive as a signed letter. Open **View marriage offer** on the sender's thread to inspect or respond. See [Arranged marriage offers and cultural weddings](#arranged-marriage-offers-and-cultural-weddings) for the choices and deadline.

### Promises to inform someone or send for them

> Preview: source-backed message commitments and summoned meetings have substantial implementation and partial native evidence, with further acceptance open.

An NPC's clear promise to inform another named person can become a real message. While the conversation is still open, the promise can be corrected or withdrawn. Explicitly closing the conversation releases accepted outgoing commitments; a temporary screen handoff is not the same as finishing the talk.

The recipient learns the delivered message, not everything you privately discussed. Asking an NPC to pass on an offer does not make the recipient accept it. A question needs a real answer and return delivery. A summons is an invitation that can be refused; acceptance still needs a safe location, travel, and an agreed stay.

For a direct subordinate meeting, state the person, place, purpose, and length of stay. Keep the distinction between **waiting for arrival** and **time spent together after arrival**. A promised arrival is not evidence that the NPC is already present.

Use **Alt+A** in the ready individual or group conversation to find the supported meeting action and review its terms.

### Party announcements

> Preview: party announcements and later individual reactions are part of NPC Lives; broader acceptance remains open.

Use **Announce** for a statement intended for your actual traveling party. It records what eligible party members heard without generating an immediate round of group replies. It does not address every person in the settlement, every member of your clan, or another party in your army.

People who heard it may react individually when you later approach them. An announcement such as “We leave for the coast tomorrow” is remembered speech, not an order that moves the main party or creates an agreement. Use the action builder for a mechanical commitment.

The action builder shortcut is **Alt+A**. **Announce** itself is the labeled screen control; it is different from the normal **Enter** send action.

## Events and NPC personal lives

### Town events and tournament celebrations

When a social event is announced, visit the named town and use **Attend the announced Bannerlord Reign social event**. If you leave an active event, its **Return** option can reopen it while available. These are opportunities with closing windows; an announcement is not a permanent quest marker.

Culture shapes the gathering. You may encounter feasts, fairs, dances, performances, contests, or outings. Events proceed through phases, giving different opportunities for introductions, group conversation, competition, or quieter exchanges. Tournament celebrations connect the local social scene with the winner and prize.

Participation can develop relationships and award modest player skill experience. A real exchange matters; repeatedly opening a screen does not count as participation. See Participation XP for its settings.

![In-game screenshot - Courtyard Dance: Zotyra is Active while other guests are Available. The current phase is shown at the top; Wait Approach, Next Phase and End Event are on the right.](assets/social-event.png)

### Wilderness encounters and personal matters

While traveling outside settlements, you may encounter a contextual scene involving eligible party heroes. Terrain, time, and companions affect its presentation. You can investigate, talk, apologize, challenge, avoid the issue, or end the exchange according to the situation.

These scenes can also bring a developing rivalry, romance, shared secret, or obligation into the open. A private concern is different from a public court matter. Events do not need to occur during every journey, and the game avoids opening them over battles, sieges, or other unsafe interfaces.

![In-game screenshot - Wilderness roleplay: Morning Shade and Unfinished Weave shows Ulagara and Temurtai as active attendees, with the forest scene, encounter, narration and reply area beside them. Use End Event to leave.](assets/wilderness-event.png)

### Approach, invitations, and personal stories

> Preview: NPC Lives has implemented stories and partial native tests. Meeting travel, leave/return, some mission outcomes, and final acceptance remain in progress.

With NPC Lives enabled, people have activities and may be busy, relaxed, worried, or ready to ask for help. Companions and eligible guests actually accompanying you can invite you into personal experiences. Being in the same kingdom is not enough to receive every private invitation.

To hear an outstanding invitation again, open a private conversation with the companion and select **Approach** with the message box empty. After you accept, open **Quests** to see the recap and next step. Choose **Continue story** when you and your companion are at the agreed place. The **Story Locations** settlement option opens the same entry. Outings and longer stories can mark a revealed destination with **Track destination**. Finished stories keep their outcome in Quests. Look for **Party records** in Party Chat to review leave, meetings, or announcements.

Some stories involve a practice duel, a hideout, an item, or travel. Those require the real game outcome. A story describing success cannot grant a victory, a reward, or a completed mission by itself. Lasting experiences, belongings, pets, and character development are intended to remain part of later conversation when actually established.

### Personal leave and changing plans

An NPC asking for leave may have a private reason. You can discuss it, ask them to wait, or negotiate the arrangement. Repeating the same argument does not create unlimited persuasion credit. They can remain unwilling to disclose a concern or accept your request.

Agree separately on any delay **before departure** and the time **away after departure**. Accepting time away does not permanently dismiss the character or recruit a replacement. Native return and duty restoration belong to the agreement's lifecycle, so inspect its status if the person seems overdue.

Turning off new NPC Lives invitations stops new starts; existing commitments and safe recovery may still need to finish. It does not erase memories or make an accepted journey vanish.

### Attention, jealousy, invitations, and rescues

People can notice you giving attention to others without overhearing the private contents. Neglected acquaintances may ask to talk; their temperament and what they actually witnessed affect the complaint. An approach is not proof of romance or wrongdoing.

You may also receive invitations from local nobles, friendly patrol interceptions, or a chance to speak after a battle or prison rescue. These use the actual people and circumstances. Rescue conversation is separate from the native release or reward.

**Options → Player attention and NPC approaches** has a master switch and separate preferences for attention, jealousy/neglect, keep invitations, patrol interceptions, and battle or prison rescue dialogue. Turning them off changes new approaches rather than undoing completed rescues.

## Town life, residents, and tavern visits

### People you meet can become persistent

> Preview: persistent residents and Homes are implemented, with remaining native recruitment and reload acceptance work.

Beginning an explicit Reign conversation with an eligible peaceful adult civilian, guard, or soldier can make that exact person a persistent character. Their encountered appearance and original work matter. Ordinary native shopping or asking directions does not need to turn every passerby into a new biography.

The same person can be recognized later instead of being replaced with a generic extra. Their hometown and earlier life remain relevant after recruitment. A narrative family is not automatically a set of native Hero relatives; ask naturally rather than assuming empty native family links mean they have no household.

### Visit the homes

Use **Visit the homes** in a town, castle, or village. The directory lists known residents who belong there and are currently available. Select a resident to enter the private home conversation. Directory neighbors are not automatically listeners.

**Visit in person** takes you to the actual resident's scene and conversation, where available. It complements the private chat shortcut. If someone has left, changed duty, or joined you, recheck where they actually are rather than assuming their old card guarantees presence.

To recruit a resident, ask for voluntary agreement and review any price, companion capacity, and duty-release conditions. A soldier leaving service needs lawful release and real manpower accounting. Permanent recruitment is different from inviting a temporary visitor.

![In-game screenshot - Homes directory: known residents at home appear as cards above the conversation area. Select a resident for home chat, or use Visit in person for the native settlement visit.](assets/homes-directory.png)

### Visit the Madam

> Preview: the town tavern venue is implemented and deployed in its recorded edition; full native acceptance remains open.

In a town's tavern submenu, **Visit the Madam** opens a staffed venue with a madam, worker cards, conversation, and optional scenes. Adults have persistent identities; they are not newly invented for each visit.

Discuss the people and payment with the madam, then review the exact participant and price confirmation. Only the confirmed participants join the private visit. Choosing a card or discussing a price is not payment. Campaign time stays paused until you leave the visit.

To propose the exact terms yourself, press **Alt+A** and choose **I wish to arrange a private visit…**. Read the selected names and total before accepting the payment prompt. If the available roster changes while you negotiate, reopen the current offer before trying again.

**Enter** sends a ready contribution in this venue; **Escape** closes a portrait preview first or leaves the venue. **Alt+A** opens supported actions when the current conversation is ready.

The scene-image switch is separate from portrait generation. Arrival and **Look Again** images illustrate the confirmed cast. Missing AI portraits can use native presentation; they are not permission for an automatic bulk image purchase.

Repeated confirmed visits can produce **Whoremonger** gossip and a lasting reputation, with particular consequences for a spouse. A quiet period can let an active rumor subside; an established reputation is harder to lose. Staff can be recruited only through voluntary, supported agreement, and the venue replaces departed or retired workers with distinct people.

![In-game screenshot - Visit the Madam opening screen: the madam and worker cards are above the scene and conversation areas. No visit is agreed yet; scene images are OFF and a reply is pending in this example.](assets/tavern-house.png)

### Clothing, drinking, and firm refusals

Characters can change outfits through a supported conversation request. A preview lets you compare the old and proposed appearance before keeping or reverting a change. Equipment, ownership, and eligible clothing still matter. Mounts and horse equipment are not wearable clothing props.

Narrated drinking can build a persistent level of intoxication through an actual shared activity. A mention of a drink is different from a completed drink. Intoxication can affect how someone speaks and later recovers; it should not reset simply because you close the chat.

NPCs can maintain firm refusals and negotiate for their own reasons. A prior gift does not purchase universal consent. A serious new reason or different terms can be relevant, but endless repetition is not a guaranteed way around a refusal.

## Relationships and starting a family

### Friendship, romance, and long memories

You can build affection through shared time, conversation, help, and compatible interests. Background relationship processing can also bring people closer or create friction. One person may feel more strongly than the other.

Romance can progress from flirtation to a closer and more serious bond. Same-sex romance is supported. Rivalries, favor debts, marital conflict, and shared secrets can become ongoing stories rather than temporary mood changes. A life-changing act carries more weight than a routine compliment, especially when the benefit actually reached the recipient.

Affairs and flings depend on the people involved and can lead to jealousy, rumors, pregnancy, estrangement, and public consequences. One willing person cannot supply the other's agreement. A marriage can deteriorate or end; its consequences can extend beyond the couple.

### Marriage and NPC matchmaking

Native player courtship remains available. Use the [arranged marriage flow](#arranged-marriage-offers-and-cultural-weddings) to negotiate a named couple through their clan leaders. A match and its final marriage can happen at different times.

With **Use Reign-Controlled NPC Marriage** enabled in Reign's MCM, background matchmaking favors clans of comparable standing. A lower-standing clan may need to pay compensation. Royal matches with landless houses require a rare opportunity as well as approval and funding. A completed match can improve both leaders' relations. A formal refusal can damage the proposer's view of the other leader, and identical refused terms are remembered. Changing the matchmaking setting preserves existing marriages.

**Leave your spouse by letter** asks an eligible married NPC to end their existing marriage. The NPC must consent to the exact terms. Separation takes effect with a private notice and can badly damage relations with the former spouse's clan. A later marriage needs its own agreement.

### Arranged marriage offers and cultural weddings

A clan leader can propose a match for you or an eligible member of your clan. To start a proposal, open **Alt+A** with the eligible clan leader and select **Propose an arranged marriage…**. Confirm both names, which clan a spouse would join, and the agreed gold, items, captive release or transfer, and eligible land. The exact accepted terms carry forward to settlement.

1. Open **Correspondence** with **Alt+M**. Select the issuing leader, then choose **View marriage offer**. You can also use the action builder with that leader in an eligible conversation.
2. Choose **Accept this marriage proposal**, **Refuse this marriage proposal**, or **Request a meeting with…** when available. You have 30 campaign days from delivery to respond. A timely sent acceptance or refusal stays on record while the courier travels. An unanswered offer can expire. Refusal and expiration have different relationship consequences.
3. For a meeting, choose an eligible town and check the arrival estimate before sending the request. There is one timed visit for the offer. Speak privately with the prospective spouse to learn their answer.
4. For an agreed player-clan match, select **Marry now** or **Hold a ceremony** when the choice becomes available. For a ceremony, choose from the towns the couple can safely enter. The booking gives you a date and attendance window. Other eligible NPC matches can schedule a wedding automatically.
5. Attend the scheduled ceremony and complete its cultural stages. During the ceremony, an eligible player can open **Alt+A** and choose **Withdraw from my wedding…**. At finalization, check the spouses, clan move, and completed transfers. Guests return to their ordinary duties afterward.

> Installed. One Aserai playthrough in Bannerlord on a disposable save verified the courier, meeting, all three stages, settlement, guest release, and reload. Other cultures and interruption paths have more limited acceptance evidence.

For a wedding arranged as part of diplomacy, check the completed settlement after the ceremony. A verified marriage can apply the agreed relationship change between the sponsoring leaders in that campaign. A scheduled booking or an unconfirmed report can still be pending. Past marriages remain part of a character's history even if their later spouse changes.

See [Marriage actions and wedding choices](#marriage-actions-and-wedding-choices) for the exact builder routes.

### Having a baby: the important change

**A new player-parented pregnancy can begin only through a qualifying intimate event in an individual Reign conversation.** Bannerlord's background spouse-visit pregnancy system is disabled for the player and their spouse. Simply marrying, waiting together, traveling with your spouse, or sharing a settlement will not create a new child parented by the player.

This applies whether the player would be the mother or the father. A group conversation, a letter, or an announcement is not the individual-chat conception route. The relationship, adult eligibility, reproductive age, biological pairing, and family restrictions still apply. A qualifying scene creates an opportunity, not a guaranteed pregnancy.

When the qualifying scene reaches its reproductive choice, read the actual inquiry. **Proceed** allows the conception opportunity to resolve. **Pull Out** prevents that opportunity and returns the choice to the conversation. Reopening or repeating a cancelled choice does not create another roll for the same event.

![Diagram — Player family route: eligible individual roleplay leads to a real choice; pregnancy is possible only after proceeding and valid game checks.](assets/family-flow.svg)

### Pregnancy, parentage, and pregnant companions

Reign distinguishes biological and legal parentage. A pregnancy can be private, and revealed illegitimate parentage can bring social consequences. A child's recorded history is not just whatever someone last claimed in dialogue.

The action selector can also expose a confirmed concealed illicit pregnancy when the required knowledge exists, with optional known paternity. That is a public disclosure with consequences, not a guess based on a rumor or an omniscient way to discover a secret.

With **Restrict Pregnant NPCs From Combat** enabled, pregnant NPCs withdraw from field duties and cannot start normal combat or military orders. They seek a safe fortification; party command may transfer or the party may be handled safely. This setting excludes the player character.

Birth restores ordinary eligibility, but it does not magically recreate an old party. Switching the setting off likewise does not reconstruct a party that was already disbanded. If your pregnant companion is unavailable for a patrol or duel, check this setting before treating it as a broken order.

### Children and Family Chambers

Use **Family Chambers** from Royal Court or **Explore the keep → Castle Layout** to find eligible adults and children present in that household. Adult cards and child cards are connected: selecting a parent helps you find their children, and selecting a child helps identify available parents.

Use **Escape** to return from the Family Chambers screen. It is a screen-navigation key, not a decision about the family.

Children receive age-appropriate family conversation, not adult romance or military orders. They can remember childhood interaction, with very early memories treated differently as they grow up. Education and normal skill information remain visible in the appropriate native interfaces.

![In-game screenshot - Family Chambers before entering a scene: choose eligible household members from the noble and child lists, then use Enter Scene. Return to Court leaves this screen.](assets/family-chambers.png)

## Gossip, reputation, and witnessed deeds

### Read your Rumors & Reputations Log

From the campaign map, press **Alt+L** to open your **Rumors & Reputations Log**. Favorable accounts appear on the left and adverse accounts on the right. Select an entry to read the deed, its date and how you learned about it. Each page scrolls independently. Use **Older**, **Newer** and **Refresh** to follow a story. **Reach unknown** means you have yet to learn how far it travelled.

### Gossip is not proof

At a crowded court, a noble outside the speaking circle can still hear you. Up to 50 eligible guests can attend a social event, with five active speakers at a time. The most inclined eyewitnesses get a chance to start telling the story. A close, loyal friend may keep quiet. News can pass through friends, clans, kingdoms and their allies as listeners meet or receive word.

Each account has a number. Hearing it twice from the same source carries one consequence. Learning firsthand that a second eyewitness agrees can give a listener more reason to believe it. A public accusation establishes who made the accusation. The charge itself needs evidence.

### What your reputation changes

A close ally, a strict noble and a rival may judge the same remark differently. A foreign noble calling the ruler by a pet name in public risks a different reaction from the same words in private. Open flirting between two people married to others can have much greater consequences. An innocent relative's own relationship stays intact, even when an informed house considers the scandal in a marriage, petition or alliance.

The opinion you have built matters. A hero at +80 who loses 25 points still has +55. A noble at +20 who takes the same loss falls to −5. A notable's opinion can change which volunteers are available. Local notables and the settlement owner can also affect the price offered to a trader.

### Reputation names you may see

An arena victory, a battle, a retreat, a public insult or a ruler's decision can each leave a distinct account. A result reported to both realms can travel farther than something seen by two people at a tavern. For an older campaign, the pre-conversion records remain in the character editor's archive. After conversion, new social consequences follow the people who actually hear about each deed.

### Managing a damaged name

Find out which account the listener knows. You can address the underlying act, make amends to the person harmed or commission your Spymaster to challenge a discovered story. Corrections travel, too. A listener who has yet to hear the correction may still act on the original.

### Earning trust over time

A person's opinion of you and their willingness to confide in you develop separately. Direct gains of up to ten points share a daily allowance for each NPC. One larger event can raise that day's total to its own value. Earlier gains count toward it and losses still apply. Public deeds can also earn goodwill with someone who hears about them.

Personalities open up across distinct days of contact. Openness affects the pace. Even a friendly character may share family history privately while keeping a secret in reserve for someone they have trusted for weeks. Rulers and their nobles can become closer or more distant each week according to their personalities and political views, including while apart.

## Keeps, households, and training

### Castle Layout and room conversations

Choose **Explore the keep → Castle Layout** to see the household's rooms and available people. Room placement reflects time of day, roles, and current availability. A courtier may be in the library in one part of the day and dining later.

**Escape** returns from Castle Layout to its origin. Room choices themselves use the displayed controls.

Rooms include the gardens, noble solar, library, training yard, inner and stable courtyards, small dining chamber, portrait gallery, main hall, chapel, throne room, baths, guest bedrooms, royal bedroom, and battlements. Selecting a room opens its supported conversation context. The people shown are the people available for that session; a bedroom assignment does not itself establish an affair.

Castles have the keep exploration and household routes as well as towns. Court authority, ordinary household access, and government access are separate permissions. You need not own a kingdom just to understand what a public room or household interface is showing.

![Layout example — Castle Layout: choose an occupied room to find its people instead of searching an entire native scene.](assets/castle-layout.png)

### Training Yard

Use **Visit the training yard** from the supported keep menu. Select an eligible adult traveling with your party as trainer, review the troops and displayed training rate, then choose **Train**. The trainer's Leadership and weapon expertise affect the work.

**Training advances campaign time.** It awards experience to eligible regular party troops; it does not directly upgrade them or provide free upgrade equipment. Troops already ready to upgrade cannot keep banking unlimited training through this screen.

Use **Stop** when finished. The status can say that all eligible troops are ready while time continues until you stop it. Training belongs to the currently open visit; it is not an invisible permanent training order left behind after departure.

**Escape** closes the training visit. Use the visible **Train** and **Stop** controls to manage training deliberately.

![Layout example — Training Yard: choose a trainer, inspect party troops, and watch the training status before stopping.](assets/training-yard.png)

### Household pictures and privacy

**Castle Chat Image Generation** controls room scenes independently of general portrait replacement. A room picture illustrates the chosen people and setting; it is not a substitute for their actual presence or a completed action.

Family Chambers, Homes, and room chat have different audiences. Before discussing a private matter, check which session you entered and who is selected. Someone else's nearby room is not automatically part of your conversation.

## Ruling a kingdom

### Capitals and Rule Mode

As ruler, use **Designate Capital** in an eligible town of your kingdom. At a safe kingdom town or castle, **Enter Rule Mode** opens court business. The capital provides **Royal Court** with full royal scope; another eligible holding provides a reduced **Local Docket**. Captivity, siege, and unsafe conditions can interrupt access.

Enable **Court System** in MCM if the menu is unavailable. A saved setting that turned it off stays off after an update. Owning a castle without ruling a kingdom does not automatically grant full royal authority.

The Royal Court's main areas include Court, Court History, Lands, Subjects, Diplomacy, Ambassadors, Spymaster, and Military, with entrances to Government, Royal Council, Family Chambers, and Castle Layout. Use Lands and the Economic Report to investigate a shortage before deciding how to spend the treasury.

**Escape** closes the main Court screen. In a supported conversation opened from court, **Alt+A** opens actions; it is not a shortcut for every Court tab.

The Court window fits itself to your display while keeping its proportions. Recent development work corrects its size on taller displays; check the installed version if yours looks different.

![Layout example — Royal Court: tabs lead to different kinds of business; your current location and office determine your authority.](assets/court.png)

### Hearing and deciding petitions

Petitions come from actual needs rather than a queue filled with invented emergencies. Core petitions concern food, town funds, village recovery, and soldiers for security. Read the petitioner, settlement, requested aid, and proposed commitment.

Talk with the petitioner, then use the explicit decision: grant direct aid, fund a supported alternative, or refuse. Conversational sympathy alone does not spend the treasury or send soldiers. If you lack the resources, a pending case does not count as fulfilled.

Direct soldier aid detaches real troops while protecting a minimum home defence. An expedition can suffer losses and returns through its recorded route or a safe fallback. Gold alternatives can be costly because they fund the replacement work, not merely the face value of a few items. Petitions do not simply vanish because you postponed them.

> Try this: open a food petition, inspect the affected holding, and compare direct aid with the funded alternative before deciding. Check Court History afterward for the recorded result.

![In-game screenshot - Court audience: an ambassador presents an International request. Read the request and conversation, then use the separate Review Decisions, Confirm, Refuse Request or Postpone controls.](assets/court-audience.png)

This audience concerns an envoy's offer to fund a friendship ceremony. Talking through an offer and confirming a decision are separate steps; read the final terms before confirming.

### Noble disputes, visitors, and patronage

> Preview: broader noble, international, household, visitor, and patronage business exists in the court implementation; it is separate from the certified core relief-petition slice and has further acceptance work.

Court life also includes noble disagreements over precedence, insult, scandal, family affairs, property, and more serious misconduct. Hear each actual principal, consider the known evidence, and read the available ruling. A losing side can accept, resent, or resist your judgment. An accusation does not automatically establish the accused behavior or its reputation.

Foreign court matters use the relevant international participants and authority. A local household quarrel is not permission to commit another kingdom to a treaty. Native marriage, custody, imprisonment, or death still needs its actual supported game action; conversation cannot bypass it.

In international audiences, **Review Decisions** can show a ruler's exact terms or a counteroffer. A visitor may convey a ruler's position while confirmation is still pending. Review the current terms and use **Confirm** when the decision is ready. If a noble hearing closes or the case changes, reopen the current judgment from Court history before taking a follow-up decision.

Noble visitors can make courtesy calls, introduce themselves, or bring family introductions. A reserved visit can temporarily make someone unavailable for an office or other duty. A social introduction is not an accepted marriage.

Patronage brings artists and supported commissions into court life. Review the named work, price, and delivery before funding it. Discussion alone does not grant a commissioned work or its benefits; only a properly paid supported commission does. Some audiences provide characterization without a mechanical reward.

### Chancellor and delegation

Ask an eligible person in direct conversation to become Chancellor, agree on pay, and review the appointment. The Chancellor is a capital-resident docket office, separate from the Royal Council seats. It may require leaving an incompatible governorship or field command.

Appointment begins inactive. Activation and deactivation take effect at the next scheduled morning docket boundary, rather than immediately rewriting the day. Active service costs its agreed daily salary and suppresses ordinary petitions. Unpaid service cannot continue indefinitely.

Delegating often can give you the social appearance of an absent ruler. Captivity has an emergency Chancellor lifecycle and a handoff after release. The old Regent is retired; historical Regent entries do not mean that office still governs your current court.

### Offices and the Royal Council

Court work depends on capable, loyal, trustworthy people as well as skill. Steward, Economic Advisor, Foreign Advisor, Marshal, and Spymaster duties use different talents. Absence and conflicting duties matter. Do not assume appointing the highest visible skill guarantees the best outcome.

The Royal Council has War Councilor, Spymaster, Economic Advisor, and Foreign Advisor seats. One person cannot occupy every major seat. Select the War Councilor through the War Council. Economic and Foreign Advisors must be eligible and available for residence at the capital.

Ask the relevant advisor for a briefing or a fuller explanation. Advice is advisory: it does not issue a war order, pay a grant, change a treaty, or secretly settle a relationship. Only present participants share that council conversation.

> Preview: Royal Council residence, briefings, routing, and capital changes have implementation and interface evidence, but their full native/provider acceptance remains open.

![Layout example — Royal Council: occupied advisor stations surround the shared transcript; advice still needs your separate decision.](assets/royal-council.png)

### Economic reports and court supply

Open the Economic Report to inspect the realm's condition, including food and military burdens. Hover food information for reserve and projected-shortage explanations. Compare actual village output with healthy output; a town's full market is not the same as its settlement food reserve.

Court transfers require actual stock, money, a valid route, and the necessary ownership or consent. A negotiated shipment is not free food. Spent resources and incoming cargo must be accounted for before you assume another grant is affordable.

If workshop or caravan profit is marked unmeasured, read that as unavailable ledger information rather than zero earnings. See [Economy and survival](#economy-and-survival) for how population, relief, and military costs interact.

![In-game screenshot - Economic Report: compare settlement information on the left, prepare a transfer request in the middle, and review the kingdom overview, military logistics and Economic Advisor on the right. Read the report date; displayed amounts belong to this campaign.](assets/economic-report.png)

## Government and political participation

### Your kingdom's institution

Government represents organized political members and constituencies alongside the ruler and noble pressures. Its parties have platforms, members, speakers, coalitions, and differing interests. Government trust reflects the institution's politics. Personal trust and reactions to witnessed deeds belong to each individual.

| Institution | Typical representation |
|---|---|
| Imperial Senate | Town and village notable constituencies |
| Great Council of Peers | Qualifying landholding clans |
| Grand Veche | Landholding clans and town merchant/artisan constituencies |
| Oenach | Landholding clans and village headman/landowner constituencies |
| Majlis al-Shura | Landholding clans and town merchant constituencies |
| Great Kurultai | Qualifying landholding clans |
| Great Thing | Landholding clans and town/village notable constituencies |
| Council of Estates | Landholding clans and town notable constituencies |

Use **Royal Court → Government** for the ruler view. **Castle Layout → Government** also provides the supported public view; viewing it does not make you ruler. A new kingdom's **Founding Charter** lets the player review the institution and its starting authority. Confirming a charter is a constitutional choice, not a cosmetic culture selector. Existing kingdoms retain their recorded constitution.

> Preview: Government's expanded participation, hearings, proposals, consent, and persistence have reopened acceptance work. Follow the installed edition's actual screens and current recorded decisions.

![In-game screenshot - Government Agenda: choose a matter on the left, read its stage, sponsor and proposal terms in the middle, and inspect member positions on the right. Record my position declares your choice; the scheduled decision comes later.](assets/government.png)

### Authority and the ruler's limits

Government authority ranges from advice, through political pressure and reconsideration, to required approval for important decisions. At stronger levels the ruler may need a conscious override or a constitutional change; at the strongest level major actions can be blocked until approval is obtained.

War, peace, treaties, policy, taxation, major spending, fiefs, and serious justice can fall within that authority. A valid military or diplomatic action is not permission to bypass Government. Relief and espionage have different classifications, but parties can still care about them.

Increasing authority gives the institution a stronger role and brings public benefits. Reducing it through agreement differs sharply from forcing it down. Forced reduction can damage trust and relationships across the realm. An NPC's explicit consent protects only the person or clan they can actually represent, for the exact proposed change; it is not a permanent blank cheque.

### Joining Government without a crown

You can read public records, prepare proposals, approach members, and seek support before holding a seat. Admission depends on the institution. A noble seat needs actual qualifying clan leadership and land. A civic mandate needs an eligible constituency, endorsements, and the supported adoption and decision process.

If a seat is occupied, its holder does not lose it merely because you ask. Transfer consent or a lawful recall route may be required. Political sponsorship cannot invent an extra seat, give you someone else's vote, or make you a vassal by implication.

A member can vote, support proposals, join political work, and seek party responsibility. Membership does not grant treasury access, military command, or a Royal Council seat. A title such as **Senator** describes a real recorded office, not permission to direct the kingdom.

### Proposals, sponsors, parties, and sessions

Use **Prepare a proposal** and **My Proposals** where available. Choose the real kingdom, action or policy, target, and enactment or repeal terms. A draft is not a law. Changing its terms can require renewed support.

In a supported conversation, **Alt+A** opens the action selector for political requests and the proposal route. **Escape** returns from the Government screen; inside the action builder it cancels that builder instead.

Seek an eligible sponsor or party adoption. A willing member's personal support, a party's nomination, formal presentation, a vote, and actual enactment are separate stages. Speakers coordinate party work; they cannot turn their personal opinion into every member's ballot. An unused or unsupported nomination can expire rather than silently becoming law.

Seats and future voting shares follow actual constituencies and territorial changes. A new holding can add representation; losing one can suspend it. Existing matters preserve their recorded voter roll rather than handing an absent member's vote to a newcomer. Crown and member weight also depend on the constitution, so do not assume every decision is a simple equal headcount.

![Diagram — Political route: draft, obtain support, secure adoption, present, vote, then verify enactment.](assets/government-flow.svg)

### Hearings, recess, and political bargains

Public hearing speech enters the record but does not by itself spend gold, enact a policy, change a ballot, or create a private deal. Check attendance: absent members are not silently present in the conversation.

For persuasion or a political bargain, speak with the actual available member in the supported individual conversation, including during a recess. There are no magical hearing buttons that guarantee a bought vote. Any accepted payment needs clear mutual terms, actual funds, and the right recipient. A deal depends on the promised obligation really being fulfilled.

Political promises affect consideration; they do not guarantee every final vote. Read the recorded position and outcome. Changing your mind, missing a deadline, or failing an obligation can have consequences even if the original conversation sounded friendly.

### Resolutions, edicts, and follow-through

Government business spans relief, food and agriculture, trade, security, defence, war and peace, raids, espionage, diplomacy, justice, construction, prisoners and households, and taxes or obligations. An edict or policy can benefit one area while burdening another.

Read the current target, completion route, deadline, and tradeoffs. Paying money is not always the same as supplying goods or improving an actual settlement condition. A promising speech does not complete a resolution; check the requirement and whether the game recorded it as fulfilled.

For a construction obligation, verify the named project and deadline before accepting. Watch for the game's completed-project result while that resolution is active. Paying into a reserve or leaving the project queued can help the work along, but fulfillment requires the correct project to finish by the deadline.

## Diplomacy, ambassadors, and Clan Accords

### Talking to the right authority

Rulers can negotiate war, peace, tribute, and longer agreements. NPC rulers also pursue their own policies according to personality, relationships, domestic pressures, current wars, and realm condition. You are not the only person capable of making the map change.

A courtier can discuss an alliance without having power to grant it. An ambassador can negotiate only within their actual mandate. Ask who can decide, agree on the exact terms, and inspect the resulting agreement or native change.

Use **Alt+A** in an eligible conversation to build a supported diplomatic action. For a written approach, open Correspondence with **Alt+M**, select the contact, then use **Alt+A** when the letter composer is ready.

Turning **Enable Ruler-Driven NPC Diplomacy** off also lifts Reign's special restrictions on ordinary native war and peace proposals. Use **MCM → Bannerlord Reign → Execution → Execute Diplomacy Actions** to control whether supported Reign diplomacy can take effect.

Political Pressure reflects friction or cooperation between realms and domestic lords. It can lead to peace, aid, trade, threats, or war. A ruler choosing foreign friendship may disappoint domestic supporters; supporting an angry noble faction may damage foreign relations.

### What agreements can do

Supported diplomacy includes ordinary and tribute peace, reparations, settlement concessions, surrender, trade, non-aggression, alliances, defensive pacts, independence guarantees, prisoner exchanges, ransoms, hostage guarantees, border restraint, caravan protection, supply, loans or subsidies, paid neutrality, paid war entry, and dependent political arrangements.

Compound packages can link several terms. Review who pays, who gives up territory or prisoners, which enemy is named, the duration, and whether it is public. Some arrangements directly alter Bannerlord state; others record obligations enforced when relevant events occur. A promise of supplies is not an already completed shipment.

An incompatible war can break treaties and damage trust. Peace does not necessarily recreate an agreement that ended. **Temporary Truce** and **Trade Embargo** are retired legacy action names; use the supported alternatives instead of assuming those old labels execute.

### Outbound and resident ambassadors

From Court's Ambassadors area, post an eligible ambassador, assign supported information, relations, or trade work, and recall them when appropriate. Postings occupy limited capacity and persist over time.

A resident foreign envoy comes from another peaceful ruler to your capital. They travel, arrive, and reside there rather than appearing instantly. Capital movement can relocate the posting; war can recall it. An envoy's conversation and authority can pass to a successor without wiping the state's diplomatic history.

An official envoy cannot grant something outside their charter, regardless of how persuasive you are. Refer an unauthorized request to the foreign ruler. Distinguish an ambassador's personal feelings from the terms they can officially approve.

![In-game screenshot - Ambassadors: your Foreign Advisor is on the left; foreign envoys have separate cards with their realm, location and travel status. Appointment, dismissal and Establish Relations are distinct controls.](assets/ambassador.png)

### Clan Accords

> Preview: Clan Accords have source and contract evidence; their complete installed native lifecycle still needs acceptance.

Clan Accords are smaller cooperative arrangements between the player ruler's clan and an NPC clan. They are not kingdom treaties. A lesser eligible adult noble can arrange an accord for their clan through explicit agreement; it does not always require the clan leader to negotiate personally.

Use **Alt+A** in the ready conversation to find the supported Clan Accord action. **Escape** closes the Clan Accords management screen.

| Accord | Practical benefit |
|---|---|
| Trade cooperation | A modest continuing income benefit |
| Mutual Watch | Better security in owned towns and castles |
| Agricultural exchange | Help with village household growth |
| Artisan exchange | Help with town prosperity |
| Garrison cooperation | Lower garrison wage burden |

Available slots grow with clan tier separately for each accord type. Benefits can stack, and a valid accord can begin helping new holdings acquired later. Review capacities, partners, arrangers, and benefits through the **Economy** entry beside the campaign date and its Clan Accords screen.

Peaceful allegiance changes or an arranger's death need not end an accord. War with the partner's faction or clan elimination ends incompatible arrangements. Voluntary cancellation can hurt relationships; wartime termination has different rules. Peace afterward does not automatically sign them again.

Accords can build goodwill but do not grant votes, military authority, or Spymaster access. **Mutual Watch** is cooperation, not a hidden unlimited intelligence-report service.

![Layout example — Clan Accords: inspect each partner and accord type, then confirm deliberately before cancelling.](assets/clan-accords.png)

## Spymaster and covert work

### Appointing and using a Spymaster

Appoint an eligible Spymaster, then use Court's **Spymaster** tab. Roguery matters, alongside the person's overall fitness for office. There are limited concurrent missions, and an officeholder with active work cannot simply be replaced to erase its consequences.

Choose the mission, actual target, and shown terms. Read cost, duration, difficulty, and risk of detection before starting. A routine mission and an assassination are very different commitments. An unavailable target can invalidate work, and spent money is not automatically refunded.

![In-game screenshot - Spymaster: choose a mission tab, target and operation, read its assessment, then use Commit the Operation when ready. Reports and report details appear below; Archive is a separate tab.](assets/spymaster.png)

### Intelligence and sabotage

Intelligence work can investigate land, skills, relationships, rumors, and reputations. Counterintelligence searches for foreign agents. Sabotage can disrupt food contribution, construction, security, or loyalty for a period of time.

Better expertise helps but does not guarantee success or secrecy. Important and well-protected targets are harder. Read the returned report: an attempt is not a successful disruption, and detecting activity is not always identifying its sponsor.

For timed settlement sabotage, a successful report requires the effect to be observed in the game. Check the target and report details before paying for a second attempt. Social mitigation also keeps a recorded result, so a delayed report can recover after a retry or reload of the matching save.

NPC kingdoms can also disrupt food production in villages supplying an enemy town during wartime. This activity uses the NPC kingdom and runs alongside the Spymaster missions you choose. Its disruption wears off and food relief continues. Use Court's **Economic Report** to check food supplies when planning for a siege or shortage.

### Social manipulation and lethal missions

Commission **Person Rumors** on the intended subject. A successful discovery gives the office a numbered account and version. In a later operation, choose that account to spread it or embellish it. Building on a discovered adverse report is easier than inventing a story. Read the quoted cost and scope before paying.

A wider telling can reach a clan or kingdom. A listener who already credited the original deed can react to new, substantiated consequences or a successful embellishment. A challenge or retraction reaches individuals in turn. The original battle, promise or ruling stays in World History.

Assassination can kill a unique person and expose or capture your Spymaster. A captured operative can require ransom or a personal breakout attempt; rescue can fail and place you in custody too. Read those consequences before confirming. Counterintelligence and ordinary information work are available without choosing a lethal mission.

Foreign realms can recruit disaffected agents and operate against you. A friendly-looking court is not proof that every member is loyal. Exposed agents leave the active hidden pool while their history remains.

## War, armies, and temporary guests

### Giving a clear campaign order

The Campaign Command Engine supervises accepted NPC party and army orders over time. It controls the commander's force, **not your main party**. You need legitimate authority or the commander's explicit agreement.

Specify the commander, objective, target, duration or stop condition, and any troop or supply requirement. “Patrol around this town until I recall you” is different from “capture that castle.” A conditional reply or counteroffer changes the terms. Read the accepted version before confirming.

Build the command with **Alt+A** in the supported conversation. For written orders or reports, open Correspondence with **Alt+M** and use **Alt+A** with the eligible commander selected.

Orders can adapt to changing danger, war state, geography, and duties. A commander may report trouble, withdraw, refuse, or ask for guidance. Correspondence can carry those reports and their deadlines. Issuing the order does not mean it has already completed.

### Campaign objectives you can combine

| Aim | Supported work |
|---|---|
| Prepare | Create the commander's party; recruit and resupply to agreed targets |
| Travel | Go to a named settlement or valid point; return home; withdraw to safety |
| Hold and observe | Hold until recalled or for a term; patrol; scout and report |
| Coordinate | Escort a party; form an army and wait; join, leave, or disband an eligible army |
| Attack | Raid a hostile village; besiege and capture a fortification; engage a named enemy; hunt enemies in a bounded region |
| Defend | Defend a settlement or relieve an active siege |

Multi-step orders can recruit, then patrol, then hold. Recruiting still requires funds and local manpower. Settlement surrender belongs to diplomacy, not a movement order disguised as a guaranteed capture.

### War Council map and intelligence

Open **Royal Court → Military → War Council**. Inspect kingdom lords, parties, settlements, orders, and battle reports. Pan the map by clicking or dragging. It uses a fixed readable scale; the mouse wheel is not a normal zoom control.

Your realm's parties are visible. Foreign parties depend on intelligence and can be missing because they have not been detected, not because they do not exist. The selected War Councilor's Tactics and Leadership affect intelligence; without one, the ruler supplies those skills.

Drag supported orders onto valid map targets: Free Roam, Hold, Patrol, or Attack. An attack on a hostile village is a raid; an attack on a fortification is a siege/capture objective. Right-click **Remove Order** to clear a council order. A direct command already in force cannot simply be overwritten by an unrelated map gesture.

Use the **Raven** control for correspondence when you need clarification or negotiated orders. Battle reports distinguish completed outcomes from current map positions, and naval battles/parties have their own presentation.

Foreign sightings update on the War Council's scheduled intelligence sweep. Reopening the screen or choosing a different councilor can refresh the display. A new sweep still waits for its scheduled time.

**Escape** dismisses an open military-standing popup first; otherwise it closes War Council. The map orders use the mouse controls described above.

![In-game screenshot - War Council: the map is on the left, strength and reports in the middle, and Lords & Parties on the right. Peace Standing and War Standing are above the map; the settlement directory helps you find a location.](assets/war-council.png)

### Peace Standing, War Standing, and garrisons

> Preview: military standing and the revised war economy are actively being balanced and verified. Their goals are not a promised starvation timer or guaranteed food supply.

The sovereign's **Peace Standing** and **War Standing** controls sit either side of the crowned R in the revised War Council. **Automatic** adjusts peace readiness to external pressure; a manual peace strength keeps your selected target. The Royal Docket's **Kingdom Military Standing** provides the corresponding orders.

Peace standing limits automatic field recruitment. Peace drawdown selects eligible surplus healthy soldiers proportionally across troop tiers. This preserves more of the force's mix while the party shrinks. A safe subordinate lord party can release troops gradually. Field drawdown excludes the main party, heroes, and wounded troops. Current battles, army service, and a player-issued recruit and resupply order can prevent the drawdown. Released soldiers can help functioning village households recover.

War standing still needs actual funds, recruits, and provisions. In Web UI → Options → War economy → Military manning, the default automatic field target is 45%. Eligible field parties release healthy surplus troops within five campaign days, subject to combat and other unsafe conditions.

In your clan's towns and castles, open **Garrison reserves** to stand down a garrison or call up its troops. Reserve mode randomly leaves a quarter of the roster on duty, rounded up to a whole soldier, for a quarter of the full wage bill. Troops off duty receive no separate pay. They report in installments over five campaign days. Troops still outside when a siege starts wait until it lifts. If the fort falls, those outside disperse.

### Inviting a noble to travel with you

In person, ask the captor to **release a prisoner to me** and select the named prisoner. Close the conversation after the captor agrees. If the captor still controls the prisoner and a pending judgment permits release, Bannerlord offers the freed person a chance to speak or leave. Choose to speak if you want to invite them to travel with you. Their acceptance starts a 15-day visit when they join. If you let them go, Bannerlord handles their departure.

Ask an eligible noble from another clan to accompany you temporarily. This is a **Temporary Party Guest** agreement, not companion recruitment, vassalage, or a clan transfer. Agree on purpose, risk, and a fixed or open-ended term. The noble can refuse.

Use **Alt+A** in the ready conversation to build the guest request or supported revision/departure action. To speak with a guest already traveling with you, open Party Chat with **Alt+P** and select them.

A guest retains clan, identity, and equipment; their equipment cannot be treated as freely available inventory. If they led a party, their real original force remains as **[Name]'s Waiting Camp**, protected while the noble visits. Do not mistake the camp for an abandoned army to harvest.

At review, **Speak Now** opens the discussion and **Let Them Depart** begins the return. Departure can require actual travel back to the original party or a safe alternative. Asking them to leave early still requires the supported agreement; a polite farewell is not proof of departure.

If a guest you agreed to take is in your party's custody or your clan's dungeon, a qualifying agreement can first free them and then admit them as a guest. Check both results. A prisoner held by someone else must be freed through the appropriate custody route first. In a native liberation conversation, the available release-and-talk choice opens Reign's rescue conversation after the game confirms freedom.

War with their faction forces a separate risk review. Letting a guest fight their own people can lead to banishment and a permanent clan change, subject to succession safeguards. Read that decision carefully; ordinary guest acceptance alone does not authorize it.

![Diagram — A temporary guest leaves a protected original party, visits under agreed terms, then returns through a recorded journey.](assets/guest-cycle.svg)

## Duels, arrests, rulers, and civil war

### Choosing a duel

An eligible NPC can agree to a duel in individual conversation. Read the **Bannerlord Reign Duel** prompt before starting; cancelling the start is different from losing a fight.

Use **Alt+A** in the ready individual conversation to select the supported duel request and terms.

| Mode | What is at stake |
|---|---|
| Practice | Private, nonlethal sparring at ordinary hit damage within the scene. Play until the practice bout is decided. The opponent can remember it without public duel glory, disgrace, or automatic relationship rewards. |
| Training Together | Private, nonlethal sparring with reduced hit damage for a longer session. Press **Tab** with chat closed to end the training when you are ready. |
| Honor | A nonlethal challenge with ordinary hit damage whose outcome can enter public combat history, news, and reputation. |
| Lethal | Ordinary hit damage and a real death risk under the confirmed terms. Never treat it as ordinary practice. |

Nonlethal fights protect campaign health after the scene. **Practice** can end quickly because hits deal their ordinary damage during the bout. Both practice modes can give weapon experience, including from blocked hits. For longer sparring, choose **Training Together**. For troop training or arena drills, use the keep's **Training Yard** or the arena master.

The mission outcome decides who won. Narrating victory does not replace the fight. A duel used for an arrest has custody consequences and is separate from private practice. Existing native learning modifiers still affect actual skill gains.

### Arrests: accusation, confirmation, and custody

You need real jurisdiction: an eligible player-owned holding, an accused person in your party, or the supported encounter with their party. An insult in a distant conversation does not grant universal arrest power.

Prepare an accusation with its reason, then explicitly confirm the arrest. These are separate steps. Reign considers cause and evidence; a serious unsupported accusation can damage the accuser's relationships with the people who hear it. A rumor is not automatically a justified conviction.

Use **Alt+A** for the supported prepare, confirm, release, or rescind action. Opening the selector does not itself order an arrest.

During a party encounter, the accused can surrender or resist. A nonlethal arrest duel or native battle may follow. You gain custody only when the actual result places the person with you.

An eligible adult in the same settlement or already in your party can also personally surrender through **Surrender to me**. Afterward, check your party's prisoner roster for the hero. To hand over a named captive from your party, use **Give prisoners** with a separate receiving party or meet the authorized recipient at their dungeon.

**Release** frees the prisoner but retains the accusation. **Rescind** clears that accusation and its associated effect and releases the accused. Protected custody of your own realm's or clan's arrested people differs from ordinary random escape; deliberate release, death, and actual battle outcomes still matter.

![Diagram — Arrest has two decisions: prepare the accusation, then confirm; afterward release and rescind have different meanings.](assets/arrest-flow.svg)

### Captured rulers and sovereign judgment

> Preview: expanded ruler capitals, capture protection, judgments, and settlement consequences have continuing native acceptance work.

NPC rulers tend to remain at a secure capital until they can lead a substantial present army. They can relocate when a capital is lost and return after a campaign. These rules do not take away the player's freedom to travel. An army still approaching is not the same as soldiers already present.

Defeating a ruler does not guarantee capture. When a sovereign is captured, the capturing sovereign has special decisions. A player vassal or mercenary does not acquire that sovereign power just by holding the prisoner; direct handover is distinct from a routine dungeon donation.

Ordinary-war judgments can include an execution sentence, exile with concessions and a replacement ruler, or submission and annexation. Read the permanent political outcome and temporary settlement effects. Sentencing is not the same as actual death. During a pending sentence, normal sale or ransom cannot bypass it, but escape or rescue can cancel the pending outcome.

A captured sovereign must spend a waiting period in custody before a verdict. A valid handover retains the original capture date. An execution verdict has its own later deadline. Read the latest news to see whether the judgment is pending, cancelled, or carried out. A new sovereign does not automatically inherit an unfinished order issued by their predecessor.

An unauthorized vassal execution can anger both realms without granting the sovereign settlement package. The ruler feature also has life-and-death requirements; review its Options before assuming a no-death campaign preference will remain compatible. It changes no combat-death difficulty by implication.

### Rebellion and civil war

Disaffected NPC vassal leaders can begin a rebellion, and other clans choose sides. A non-ruling player vassal can also seek a rebellion through an accepted supported action. A promise of sympathy is not a clan transfer; a recruited lord must explicitly accept.

A rebel realm is a real political faction. Capture, death, surrender, and rulership determine its decisive outcomes; an unrelated foreign power capturing a leader is not automatically victory for either civil-war side. Ordinary peace cannot simply skip the special resolution.

To end an active civil war by recognizing the rebels as an independent realm, use **Alt+A** and **Resolve civil war** in an eligible conversation. The rebel side acts, and both current rulers must approve the same terms for that movement. Use **Surrender rebellion** for capitulation. Reunification comes through the civil-war outcome and judgment process.

Secret support for a future rebellion is distinct from joining one already declared. A pledge can bind a named clan to the challenge against a particular ruler while its current allegiance remains in place. Informers, refusals, summons, renunciation, and defiance can all become part of that political history.

The later ruler-judgment flow distinguishes recognized rebel independence, execution under its sentence rules, and reunification under a victorious rebel leader. Loyalist victory can lead to freedom, imprisonment, or execution judgments for defeated leaders. These are substantial campaign choices and can affect the player as well as NPCs.

Civil-war outcomes differ from ordinary conquest. Do not assume an ordinary-war annexation or settlement-effect package applies to a rebellion. Pending judgments and the sequence of decisions survive saving; inspect the remaining queue rather than assuming the first ruling resolved everyone.

## Economy and survival

### Troops cost more than in native Bannerlord

Recruiting, upgrading, and maintaining a strong army is more expensive in Reign, especially as troops become more advanced. A field army that you can buy today may still be unaffordable to keep supplied. Native perks and discounts still matter; negotiated hero or guest pay follows its own agreement.

Automatic recruitment and upgrading consider the actual payer's funds and future military obligations. Having spare kingdom wealth does not necessarily mean every clan can replenish. Manual player purchases still require real resources, without implying that every automatic safety buffer is a new player spending rule.

Prisoner ransoms follow native valuation rather than inheriting the increased enlistment price. Releasing or selling prisoners is not a way to recover the full cost of building an elite force.

> Preview: current war-economy revisions have controlled and persistence evidence, but long-run balance and human acceptance remain open. Descriptions here explain the reviewed rules, not guaranteed outcomes for every kingdom.

The higher wage base applies to regular troops in field parties and garrisons. The owned-party wage display accounts for that party's actual modifiers and discounts. Recruitment previews use the receiving party's forecast where available.

Kingdom regulars cost a little more while their realm is at war with another kingdom and a little less at peace. This applies to both field and garrison wages after existing modifiers. Hero salaries, mercenary troops and companies, and independent clans are outside this particular adjustment. See [War economy and clan trade settings](#war-economy-and-clan-trade-settings) to adjust the available cost rules.

### Recruitment uses people, not an endless pool

New regular military recruits draw from eligible village households. Heavy recruitment leaves fewer people available and slows natural household growth for a while. A depleted or badly damaged village may be unable to supply more soldiers even when you have gold.

This applies to player and AI recruitment and to supported automatic garrison and replacement-retinue routes. Existing soldiers are not retrospectively charged when the economy update arrives. Creating a new lord party does not grant a free fully funded army: its household troops depend on local people and actual money.

Transferring soldiers, returning an expedition, upgrading an existing troop, or recruiting a prisoner is different from a new enlistment. Native mercenaries and special quest routes have their own handling. Civilian caravan and fishing crews do not consume village military manpower merely by being created or replenished.

![Diagram — Healthy villages support recruits and food; war losses, raids, and heavy enlistment strain that recovery.](assets/economy-cycle.svg)

For automatic lord-party creation in NPC-ruled kingdoms, a noble clan generally needs land. Hired mercenaries can establish a party without land. Kingdom military support requires both land and an active serving lord party. Player-directed establishment and native initial or quest routes have their own rules. A landless household can still qualify for local stipends or civilian trade under [Household stipends and NPC trade](#household-stipends-and-npc-trade).

### Household stipends and NPC trade

A landless NPC noble household with a verified permanent home may receive a small weekly stipend from the clan leader who owns that holding. Eligibility looks at the family's finances, the current owner, shared kingdom, and the payer's ability to keep a military reserve. To let your own clan participate, enable **Fund Local Household Stipends** in Reign's in-game settings. Payments use your personal gold.

Eligible landed and landless NPC noble clans can sponsor land caravans. With **War Sails**, they can also sponsor sea convoys from suitable ports. Both start off. Follow [War economy and clan trade settings](#war-economy-and-clan-trade-settings) to enable them.

The sponsoring clan pays the town one formation fee, with applicable native cultural discounts. Bannerlord supplies the starting trade purse separately. Merchant crews run new parties without taking a noble away from other duties. The clan owns the party and receives its trade remittances. Older pilot caravans can keep their existing named captains and records.

Clans need enough cash for the fee and their military reserve. Chance, per-clan limits, the shared world limit, and a suitable departure location affect whether a launch happens. Turning a mode off or lowering its limit changes future launches. Existing parties continue trading. See [War economy and clan trade settings](#war-economy-and-clan-trade-settings).

### Raids, population, and recovery

Village households support production. Healthy larger villages contribute more, while devastation reduces actual output. A completed raid resets agricultural recovery; normal functioning and safer, better-fed conditions allow it to recover gradually.

A raid's damage does not end when the smoke disappears. Several damaged villages can place separate security burdens on their linked town. Recruiting may remain restricted during early recovery. A village that is not functioning cannot be assumed to produce food or recover normally.

Siege aftermath matters too. Mercy is less damaging to security than pillage or devastation. Choosing the harsher option has a continuing cost, not just a different line in the victory report.

Raid damage now has its own **food capacity** measure alongside household recovery. Severe or repeated raids can shut down new food production. A functioning village recovers gradually, and low food or security slows that recovery. Open the **Economic Report** from Court to compare food capacity, household recovery, actual output, and healthy potential for the current population.

In fishing villages, disruption reduces new catches from boats and shore facilities. Fish already carried remain in cargo. A working voyage can finish and unload. When the village's fishing capacity shuts down, boats unload before waiting ashore. Recovery allows another departure. Food shipments and relief use their own rules. **Control Center → Options → War economy → Raid food disruption** keeps recorded damage available for when you turn the rule back on.

### Food markets, settlement stocks, and relief

Distinguish food offered in a market, food held by a settlement, food carried by an army, and cargo in transit. They are not the same stockpile.

Threatened unsieged towns prioritize buying available food within their civilian budget. They cannot buy food that does not exist or spend unlimited money. Realm relief moves real food from eligible better-supplied holdings toward shortages while protecting donor reserves. It prioritizes serious projected need and loses some food along the route.

Sieges can block purchases and deliveries. A manual shipment deducts stock when dispatched, takes time, and can be held outside a newly besieged destination while cargo deteriorates. Food traveling between holdings is not immediately available at both ends.

Granary actions, normal market buying, automatic relief, and a court grant are separate mechanisms. Inspect the Economic Report's current reserve and projected trend before assuming a shipment solved a deficit. Relief can ease hunger without making a besieged or devastated realm self-sufficient.

### Garrisons, patrols, and demobilization

Stationary garrison regulars have lower wage and food burdens than equivalent field troops. Native governor, culture, building, Billeting, and Clan Accord effects retain their own benefits and costs. A patrol or visiting army does not receive the new garrison reduction just for being nearby.

Patrols use troops transferred from the home garrison. Replenishing them returns survivors before issuing another detachment. Removing a patrol outside combat returns its soldiers where supported; it does not create a fresh free roster.

Peace drawdown can return some released manpower to functioning villages, while raids and mobilization strain still matter. It provides no automatic gold payout or instant prosperity. Keep defensive needs and actual household recovery in view when changing standing.

### Battle medical discharge

Some regular soldiers newly wounded in battle can retire if they survive the battle without being captured and remain with the force they fought in. The result varies each battle. Better surgeon **Medicine** lowers the maximum possible loss. Previously wounded troops, captured soldiers, heroes, and civilian crews are outside this discharge rule. Rescue or release does not make a captured soldier eligible from the earlier battle.

Eligible retired soldiers can contribute back to functioning village households. This is separate from peacetime release of healthy soldiers. See [Peace Standing, War Standing, and garrisons](#peace-standing-war-standing-and-garrisons) for peacetime release. Medical discharge is installed. Individual battle and reload edge cases remain under review.

### Ships, ports, and military purchases

Where War Sails is present, player ship purchases, repairs, and upgrades retain native pricing. NPCs retain their native discounted ship procurement. A cheaply procured NPC ship does not become a full-value resale windfall simply because it was transferred to a friend. Captured ships retain their separate normal native resale handling.

Selling needs actual port funds. A sinking, discarded hull, or cleanup removal does not pay compensation. Governor commissions come from real eligible port business and cannot exceed the transaction. Existing ships without a known acquisition history use the documented migration handling instead of an invented past battle or purchase.

Automatic military food and mount purchases in the payer clan's own realm still pay the market, but do not create an extra tariff payment back into that realm through the old loop. Ordinary trading and foreign purchases retain their own rules. This is a targeted accounting change, not a general abolition of tariffs.

## Time, news, and world events

### A longer calendar and new-campaign differences

Reign's year and seasons last longer than native Bannerlord's, and character aging follows that calendar. Existing campaigns receive anchors so adopting the calendar does not suddenly change everyone's apparent date or age. Read the game's actual dates and agreed deadlines rather than counting native-length years from memory.

New campaigns also include a deeper younger generation in eligible noble families and authored starting-age adjustments for Rhagaea and Ira. These are new-campaign setup changes; an update does not reseed children or overwrite ages in an established save. Newer narrative profiles likewise do not silently replace the life stories of old campaigns.

Background world motion begins after the initial preparation grace period. Political incidents, court business, relationships, and rare kingdom events need actual campaign time. Waiting for a cloud response in a paused conversation is not the same as advancing the calendar.

### Kingdom catastrophes and boons

These are occasional realm-wide events, with actual economic or political effects and later endings. They are not all variations of a generic prosperity bonus.

| Event | What changes |
|---|---|
| Famine / Bountiful Harvest | Village food contribution falls / improves |
| Pestilence / Population Boom | Village households decline / grow |
| Crime Wave / Law and Order | Settlement security worsens / improves |
| Trade Collapse / Trade Boom | Prosperity declines / improves |
| Construction Stagnation / Golden Age | Building work slows / accelerates |
| Political Unrest / National Unity | Loyalty worsens / improves |
| Border Crisis | An eligible new war begins |
| Grand Reconciliation | An eligible ordinary war ends |
| Orderly Succession | An eligible NPC ruler gives way to a ruling-clan heir |

Effects persist for their recorded duration. A golden age speeds construction; it does not automatically grant every unrelated benefit implied by the phrase. Orderly Succession does not automatically retire the player ruler. The MCM catastrophe-and-boon switch controls new natural events.

### News and announcements

Important diplomacy, ruler captures and judgments, kingdom-event beginnings/endings, and other eligible public outcomes appear through news. Ordinary captures do not all deserve a royal announcement. A sentence scheduled for later must be distinguished from an execution that has actually happened.

The announcement screen pauses campaign time while you read and acknowledge it. Long reports scroll. Turning a popup category off changes presentation; it does not undo the war, judgment, or harvest. New reports also reach the normal text window, and re-enabling a category does not replay a cancelled backlog.

After reading, **Enter**, **Numpad Enter**, or **Escape** acknowledges a ready announcement. These keys can resume the campaign after the report closes.

Tournament news can reach the local social scene immediately, and team victories should credit the actual winning team rather than only the player. Firsthand participation, general public news, and a distant NPC's knowledge are still different things.

![Layout example — Diplomacy/news announcement: read the full report and confirmed consequences, then acknowledge to continue.](assets/diplomacy-announcement-readable.png)

## Arenas, tournaments, and participation XP

### Arena Overhaul is included

Use Reign's single launcher module. Arena Overhaul retains its own **Arena Overhaul** MCM settings section and established saved preferences. Do not assume that all arena controls live under the Reign AI settings.

The arena expands practice, loadout choices, companion participation, rewards, and tournaments. Talk to the arena master for the available practice routes. Fees, equipment options, and mode availability depend on those settings.

### Practice modes and companions

Ordinary practice supports configurable participants, equipment, rewards, and experience. **Expansive Practice** broadens the exercise. **Parry Practice** focuses on defensive practice. **Team Practice** adds coordinated teams. Supported modes can let you play as a companion hero, and some can give viewing heroes experience when enabled.

Choose loadouts and weapon preferences where offered. Preferred or more expensive loadouts can carry a fee; random equipment is different from buying that choice. Defensive equipment and team settings alter the practice setup rather than permanently donating those items to your party.

These arena modes are separate from the keep's Training Yard and from a negotiated private practice duel. Use the one that matches whether you want to train troops, control a hero, practice a block, or spar with a particular NPC.

### Tournaments and team victories

Tournaments can use broader prizes, prize quality and scaling, betting options, round rewards, and champion renown or influence settings. Team Tournaments have their own team-size and scoring controls. Reign's party-member team handling aims to let eligible accompanying heroes fight with you while keeping them out of opposing teams when you compete.

A team win matters as a team result in history, reputation, and celebration dialogue. An NPC winner's monetary award is separate from player prize variety. Current economy work changes NPC award accounting without removing the player's normal prize choices.

Regular tournaments also check your actual party roster while you compete, so a current temporary guest does not enter against you as an ordinary independent applicant. That protection does not continue for a former guest, or when you only watch.

The expanded elite prize pool includes ordinary high-quality weapons, armor, and mounts alongside eligible special rewards. Turning prize scaling off still leaves the expanded pool available. Recent prizes are avoided when enough alternatives exist, including after saving and loading. A prize already announced stays in place until the usual rules allow a new roll.

> Preview: bundled arena integration, party-team eligibility, and the newest NPC reward revisions retain native acceptance follow-ups. Check the installed edition's available modes and do not treat an old design reference as a roster guarantee.

### Participation XP

Meaningful completed spoken conversations can grant modest player Charm experience. Participating in a social-event phase can also provide a small learning bonus based on the actual people you spoke with. Deciding a real petition can grant Leadership experience.

These are player participation rewards, not unlimited experience for opening windows, replaying a reply, or making the same person appear more times in a phase. Normal Bannerlord learning modifiers still apply.

Control Center **Options** has an XP toggle plus overall and category adjustments. Conversation, event conversation, event learning, and petition rewards can be adjusted independently. Disabling a category does not bank old awards to reclaim when you turn it on again.

## Pictures, appearance, and memories

### Portraits and Look at them

Reign can display persistent portraits across its own screens and supported native surfaces. Shipped characters can use the shared library; dynamic people and changed appearances can use campaign-specific pictures. A missing picture does not mean the person has no identity or history.

Use portrait zoom for a larger view and **Look at them** for the supported appearance description and refresh choices. New portrait generation follows the configured image provider. It is separate from simply viewing a cached image.

Current appearance and equipment matter, especially for encountered residents. A civilian's work clothes should not silently turn into noble costume just because a portrait was requested. Normal/adult image-profile settings and outfit changes have their own boundaries; they do not grant new gameplay authority.

The shipped shared library is in the installed Reign module under **PortraitCache/_shared**. Campaign-generated portraits live in the managed ReignServer **data/PortraitCache** folder, grouped by campaign identity. Saves from the same campaign share that campaign's portrait folder.

Reign checks the available campaign portrait for that character and appearance before asking for a fresh render. If a portrait refresh or outfit confirmation stalls, return to the same character and use the existing retry or confirmation. The approved picture and its smaller versions can finish publishing after the original request was interrupted.

### View scenes and outfit previews

**View** in individual or Party Chat can request an illustration of the current scene. It uses the current conversation and relevant people as context; the resulting image can appear in the transcript and open larger. It requests an optional new image through the configured scene image route.

An image can help you visualize a situation but cannot prove that a gift was delivered, a person arrived, or a battle occurred. If clothing is being changed, use the supported before/after preview and keep/revert choices rather than treating a generated picture as a completed equipment transfer.

Castle scenes and Tavern House scenes have separate switches. Turning general portrait replacement off does not necessarily turn off every scene-image feature, and a scene may need portrait identity preparation even when native portraits remain visible elsewhere.

### The Memory Book

Open **Memory Book** from the quest interface to browse illustrated memories. The book combines recorded experiences with optional artwork. Navigate the list and selected scene rather than expecting it to be a conventional quest objective list.

An illustration is a visual interpretation of stored events. Changing or deleting a picture does not rewrite the original experience, promises, or world history. A fact can remain remembered without having an illustration.

Long campaigns can group older exchanges into compact memory while retaining their recorded sources. Ask about a specific person, place, or incident when you want to bring it back into conversation. Characters can remember the gist yet be unsure about exact wording, who said it, or whether a quoted claim was true.

![Layout example — Memory Book: choose a memory from the list and view its illustration and caption in the larger panel.](assets/memories-book.png)

### Small interface and native-behavior changes

Reign replaces supported main-menu logo/video presentation and uses its black-marble court style across major screens. It preserves usable native skill information, banners, and quest markers while hiding exact NPC relationship values.

Narrated actions in supported conversation responses use italic treatment to help separate them from speech. The action builder's protected sentence has its own presentation. Neither formatting style means an action already happened.

Reign-owned popups support consistent Enter/Escape behavior. Safety repairs also handle an encyclopedia interface disappearing during a tick, delayed native relocation races, and map-bar input during unavailable states. These are quiet stability changes rather than new player commands.

NPC-owned settlement dungeons receive the same native prisoner-holding advantage as player-owned ones. Noble prisoners may therefore remain in AI custody more reliably. The foreign-**governor** loyalty penalty is removed by the ruler integration, while foreign ownership and matching-governor benefits retain their separate effects. Those two culture rules should not be confused.

Reign disables Bannerlord's native clan blood feuds and their automatic execution queues, including old pending feud actions on load. Deliberate executions and Reign's sovereign judgments retain their own consequences.

## Saving, loading, and backups

### A Bannerlord save and Reign memory belong together

Your native save holds Bannerlord's campaign. Reign also stores memories, relationships, history, images, and other campaign state in its local server. **Save Sync** pairs a protected native save with the matching Reign snapshot.

Save with the server running. Reign prepares the matching snapshot and warns if the native save succeeds but server protection fails. An unprotected save is still a native save, but it is not proof that the matching Reign state is safely aligned. Restore service and make a new protected save rather than ignoring the warning.

Copying or renaming a native save does not invent a fresh Save Sync identity. Loading an older protected point restores the associated Reign timeline; later memories should not bleed into an earlier world.

The protected point also restores the campaign's saved calendar reference, which keeps the date and aging aligned. A legacy save that predates a verified calendar reference can show a different preparation status. Inspect **Campaign Backups** to see whether your save has a registered matching snapshot. Previewing a legacy point leaves the campaign as it was.

**Starting witnessed reputation.** Save Sync is on by default in **Campaign Backups**. In a new campaign, or one Reign has never protected, make a protected save and load it. In an older campaign that already has a protected save, load that save. Your next eligible protected save starts witnessed reputation. Unresolved court or social business can delay the switch. Once the switch happens, save again to keep the new reputation log when you return. Loading the save that started the switch takes you back to the earlier rules.

With Save Sync off, a campaign still using the old rules continues under them. Reign keeps up to two protected pre-switch copies per campaign. If you go back again after both are occupied, load a save made after the switch to continue with witnessed reputation.

![Diagram — A protected save links Bannerlord state and Reign state; restoring an old point restores that matching pair.](assets/save-pair.svg)

### Capacity and safe housekeeping

There is a limited pool of unique protected Save Sync states. Watch the warning and capacity display instead of keeping unlimited one-off saves and assuming every one is protected. Overwriting an ordinary rolling save can retire its older point where safe. Use the native save UI's supported deletion flow when removing a save you no longer need.

Capacity reflects registered protected points. A stale display, an unprotected save, or several copies of one native save can make the numbers look different from your file list. A removed registration and a registered snapshot whose data is missing are different statuses. Check the exact save point before deleting any backups.

Do not manually delete server database folders to make space. A native save can exist without its matching protected Reign point, and a renamed copy can still share the old identity. Keep intentional backups outside routine cleanup.

Close Bannerlord before using the Control Center's **Campaign Backups** cleanup controls. Choose the individual campaign, campaigns with no matching saves, or the full cleanup option, then answer the **Are you sure?** prompt. The no-save cleanup preserves campaigns with matching physical saves, imports awaiting their first load, and the shared portrait library. Full cleanup removes Reign histories, backups, campaign portraits, and related queued work. The native save files and installed shared portraits remain. An already scheduled cleanup can finish after the server starts.

### Exporting and restoring a campaign

In **Campaign Backups**, select the correct campaign and export its archive. Keep the matching native Bannerlord save with it. The Reign archive preserves campaign-side memory and supporting data; it does not contain your global provider API keys.

On restore, select the intended archive and inspect any replace-existing-campaign warning before confirming. Loading a native save from one point with unrelated server data is not a complete restoration. Keep a separate copy of the current pair before replacing anything valuable.

If **Campaign Backups** reports a failed restore and recovery of the previous state, check the campaign and save identity before retrying. While recovery is pending, keep the original native save, its Reign backup, and the archive you were importing. Reign checks the archive and the restored state before treating the replacement as complete.

Deleting a Reign campaign is destructive even if it leaves the native save file behind. Deleting all campaigns is broader still. A backup, a protected snapshot, an older native save, and a new campaign are four different things.

### Updating, moving computers, and removing the mod

Before a major update or move, export Reign campaign data and retain the matching native save and package/version information. The installation's module, writable cache, selected server environment, and shared portrait library have deliberate locations; copying only a DLL is not a complete installation.

Existing campaigns keep established identities and profiles unless an explicit supported migration changes them. Do not assume a new-campaign feature will be retrofitted. Likewise, do not assume removing a mod with saved campaign behaviors mid-campaign is supported. This guide does not claim a tested universal uninstall or cross-version save-conversion path.

## Settings and the Control Center

### Which settings window to use

Use **MCM inside Bannerlord** for game-side feature and execution switches. Use the **Control Center** for providers, server-side gameplay options, images, memory, backups, and advanced diagnostics. Arena Overhaul has its own MCM section.

Use the installed launcher's managed server on/off and Control Center controls. An ordinary browser tab or an old batch-file instruction is not necessarily the supported lifetime owner for your installed edition. Do not close or restart the server during an important request or save unless you are deliberately recovering from a problem.

### Reign MCM feature switches

| Setting | Plain-language purpose |
|---|---|
| Enable Bannerlord Reign AI World | Master game-side integration switch |
| Enable Social Events | Scheduled town gatherings |
| Enable Tournament Celebrations | Social opportunities connected to tournaments |
| Enable Party Chat | Group chat and its hotkey |
| Enable Correspondence | Letters and the correspondence hotkey |
| Enable Court System | Court, Rule Mode, and linked royal interfaces |
| Castle Chat Image Generation | Optional room illustrations |
| Tavern House Scene Images | Optional confirmed-visit illustrations |
| Enable Passive NPC Relationships | Broader background relationship processing |
| Ambient Relationship Drift | Small personality/co-presence changes without new LLM work |
| Use Reign-Controlled NPC Marriage | Relationship-aware NPC matchmaking |
| Restrict Pregnant NPCs From Combat | Pregnant NPC field-duty withdrawal and protection |
| Enable Generated Wilderness Events | Social encounters while traveling |
| Enable Conversation Relationship Changes | Personal effects of validated conduct in conversations |
| Enable Kingdom Catastrophes and Boons | Natural realm-wide events |
| Enable AI Portraits | Supported portrait replacement and generation controls |
| Reveal All Character Relationships | Optional cheat to reveal hidden exact relationships |

Disabling a switch usually prevents new work. It does not necessarily erase a relationship, undo a completed event, or recreate a previously changed party.

### Execution and server connection switches

**Execute Diplomacy Actions**, **Execute Strategy Plans**, **Execute Internal Politics Actions**, and **Execute Conversation Actions** determine whether their supported plans may create real game effects. **Enable Campaign Command Engine** governs persistent NPC orders. **Enable Ruler-Driven NPC Diplomacy** enables autonomous foreign-ruler work.

**Use Local Bannerlord Reign Server**, **Local Server URL**, and **Receive Server Action Commands** connect the native game with its server. A working chat with action execution turned off can still produce discussion without the transfer or order you expected. Correct the relevant setting deliberately; do not enable every debug control as a general repair.

The utilities **Open Party Chat** and **Open Correspondence** provide alternatives to **Alt+P** and **Alt+M**. **Alt+A** opens actions within a supported, ready Reign conversation rather than globally on the map. **Show Debug Messages** is informational; **Enable Debug Controls** exposes tools that can change a campaign or generate provider work. They are not required for ordinary play.

### Control Center areas

| Area | When an ordinary player needs it |
|---|---|
| General / launcher controls | Confirm server health and open its managed controls |
| LLM Backend and Models | Configure the dialogue provider, model routes and maximum NPC reply length |
| AI Image Generation | Configure image providers, local model connection and portrait options |
| Options | Participation XP, correspondence pacing, news, approaches, NPC Lives, ruler-related choices, and other exposed gameplay preferences |
| Campaign Backups | Save Sync status, export, import, and confirmed campaign deletion |
| Characters | Advanced inspection or correction of a person's record and portrait variant |
| Character Memory | Memory search and advanced retrieval/consolidation maintenance |
| Prompting / Castle Chat | Customize supported dialogue, room, image, and event prompts |
| Diagnostics / Logging / Log Viewer | Find a failed operation or collect a useful report |
| Audit Viewer / Conversation Diagnostics | Inspect a selected conversation's processing; captured payloads can include private campaign context |
| Action Router | Advanced action routing and diagnostics |
| World History | Inspect recorded world events and their chronology |
| NPC Lives and Story Editor | Advanced story definitions, prompts, timing, and Approach model controls under Diagnostics |
| Test and lab areas | Developer/acceptance tools, including Dialogue Lab, Relationship Director, World Test, Test Lab, Live Test Bridge, and Verification Lab |

Test tools can alter state or consume provider allowance. They are not a way to unlock the normal game. Character Editor revisions can change a campaign and may have native effects; inspect the exact change and confirmation rather than treating it as an in-character ability.

Make editor changes with the intended campaign and save point active. If a native effect is waiting for confirmation, reopen that same save so Reign can finish recording it. When using an editor undo, review the specific edit it refers to. Other recorded exchanges and newer edits can remain in the character history.

### War economy and clan trade settings

In the Control Center open **Options**, then **War economy**. You can adjust troop wages, recruitment and upgrades, village food output, garrison food savings, automatic spending reserves, and raid food disruption. A disabled group keeps the values you entered. Spending reserves protect money needed for upcoming obligations. The **Fund Local Household Stipends** switch is in Reign's in-game MCM.

1. Open **Control Center → Options → War economy → NPC Clan Trade**.
2. Turn on **Enable NPC clan caravans** or **Enable NPC clan convoys**. Sea convoys require **War Sails**.
3. Set the formation price and per-clan limit for each route. An eligible clan must cover the fee within the shared cash cap and keep its military reserve before the daily chance applies.
4. Select **Save economy options** to apply your changes.

If your installation only shows **Enable NPC Caravan Investment Pilot** in MCM, that switch runs the older land-only route with named captains.

### Provider choices, costs, and privacy

Configure dialogue and image providers separately. A provider can be configured yet temporarily unavailable, out of allowance, or unable to serve the selected model. Use the supported saved route and its diagnostic feedback.

In **LLM Backend and Models**, select the text provider and model you want. For **Ollama Cloud**, use an Ollama Cloud key, which can come from a matching global key or your Reign-only setting. If the model returns a usable speech-only reply, Reign can display and remember the words. Actions, consent, relationship changes, and special event outcomes still need a reply the game can process for effects. Check the recorded result before retrying important terms. If your model repeatedly returns only speech when you need actions, select another supported model. Use **NPC Reply Character Target** in **LLM Backend** to ask the model for shorter dialogue and narrated gestures. You still see the whole reply if the model writes more. Enter zero to remove the length instruction.

If your installation has **DwemerDistro Global API Keys** connected, Reign can use a matching key for that provider and endpoint. Choose a key when there is more than one match, or use **Save Reign-only key** to override it for this slot. Clearing an override can return the slot to its eligible global key. On setups without the shared store, use the ordinary local key field and Save controls.

Cloud requests send relevant game/conversation context to the selected provider. API keys remain server-side rather than entering the Bannerlord client. Reign's local memory worker does not mean dialogue never leaves the computer. Optional external vector storage has a different role from the dialogue provider; raw campaign prose is not simply the vector itself.

Turn detailed conversation capture on only when you need it and understand what is stored. Logs and exported diagnostic payloads can contain private fictional character information and your own chat text. Avoid sharing a whole settings file when a redacted error and selected report will do.

## Help, glossary, and edition notes

### Chat is slow or not answering

Check that the launcher-managed server is healthy, the selected text provider is configured and available, and the game points to the installation's correct local URL. Initial character preparation can take longer than a warm conversation. A long cloud response does not prove your graphics card is too weak.

Keep the pending operation's status in view. Reopening may recover a result already being generated. If the request clearly failed, use its retry path; do not send many copies of the same request or change every provider setting at once. If reporting it, keep the error, approximate time, NPC, conversation surface, and relevant diagnostics.

### The NPC agreed, but nothing happened

Check the attached action or agreement status, execution settings, actual target, funds, inventory, ownership, presence, authority, and safety. The accepted terms may involve a future date or physical travel. A new counteroffer can mean you have not yet accepted the final version.

If the game may have applied a transfer or order but its confirmation was interrupted, inspect the original result or the current roster before sending it again. Some results are recovered after the game/server connection returns or the matching save reloads. If a late reply belongs to a different conversation, reopen the original contact or hearing to review it.

For a guide, follow them. For a departing guest, allow the return journey and inspect the agreement. For a government proposal, check adoption and the actual vote rather than its draft. For a shipment, check cargo and access. These are different failures and should not all be fixed by repeating “yes.”

### A menu, person, or picture is missing

Check eligibility first. Court needs rulership and appropriate location; a full Royal Court needs a capital. Homes lists known available residents. Party Chat uses available eligible people. A pregnant NPC may be withdrawn. An ambassador can still be traveling or recalled.

For pictures, distinguish cached display from new generation. Check **Enable AI Portraits** and the relevant scene switch, then the separate image provider settings. Missing optional artwork should not be treated as a missing character. A Preview feature may also differ between the reviewed source and your installed package.

### Saving warns, preparation stalls, or a rollback seems wrong

Keep the native save. Read whether it is protected or unprotected, whether capacity is full, and whether the server is reachable. Re-establish the matching services and use a protected save or known matching backup pair. A successful native save alone does not establish that all Reign data was captured.

Use preparation **Retry** for a recorded failed stage. Do not delete database folders or invent a new campaign to bypass a recoverable stage. If an older save appears to know future events, preserve the save and diagnostic evidence and report a timeline-alignment problem rather than continuing to overwrite your only good pair.

### Quick glossary

| Term | Meaning |
|---|---|
| Native | Bannerlord's own game systems, before Reign's extra behavior |
| MCM | Mod Configuration Menu inside the game |
| Control Center | Reign's local settings, campaign, and diagnostic interface |
| LLM | The cloud language model generating the AI's words and structured responses |
| Image provider | The separately configured service generating optional new artwork |
| Reign server | Local companion service connecting game state, memory, and providers |
| Directional relationship | How one person feels about another; the reverse can differ |
| Rumor | A numbered account that a particular character has heard |
| Reputation | The opinion someone forms from the deeds and accounts they know |
| Public Standing | The archived opinion system from older campaigns |
| Political Pressure | Realm/ruler political tension or cooperation, separate from Government |
| Government | The kingdom's representative institution, members, parties, and authority |
| Clan Accord | A limited cooperative arrangement between clans, not a kingdom treaty |
| Docket | Court's pending business and recorded decisions |
| Chancellor | The separate salaried petition-delegation office |
| Royal Council | Specialized advisors; their advice does not execute an order |
| Receipt / recorded result | Evidence that a particular operation actually committed |
| Save Sync | The link between a native save and its matching Reign state |
| Timeline | The restored branch of campaign history belonging to a save point |
| Preview | Implemented behavior with outstanding acceptance or installation uncertainty |

### What is still being verified

The guide covers the reviewed code and documented behavior, not a claim that every feature has passed release acceptance. Significant open areas include Royal Council, expanded Government participation and hearings, broader court-life work, NPC Lives journeys and missions, residents/Homes recruitment, personal gossip/communications, Clan Accords, Tavern House, ruler judgments, arena integration, and recent military/economic balance.

This November 24 edition incorporates changes in the paired Reign and ReignServer development sources. Your installed release may show older controls. The guide calls out the earlier clan caravan pilot where that difference matters.

Descriptions of these areas explain what their implemented routes are for, while Preview notices flag their limits. A roadmap checkbox, a successful build, a picture, and a natural-sounding reply are each different from final native acceptance. Your installed edition can also lag behind current development source.

The manual's maintenance files retain topic-to-source coverage, source hashes, illustration provenance, and Claude/Grok/Gemini review notes. They help update the guide when the mod changes. Hardware planning figures remain provisional until representative campaign measurements are available.

This edition covers the reviewed action sentence catalog and the marriage and economy changes through November 9. The local installation includes the revised NPC matchmaking, Nord households, medical discharge, and war economy rules. The wedding evidence covers one complete Aserai route. The controlled war economy observations cover specific routes, with broader campaign balance still being tested. Preview notices indicate an edition difference or an open acceptance check. The **NPC Clan Trade** notice states its current deployment status.
