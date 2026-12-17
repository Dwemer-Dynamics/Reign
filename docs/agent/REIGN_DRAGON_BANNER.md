# Dragon Banner effects

The assembled Story Mode Dragon Banner grants one contribution per native effect family, using the strongest obtainable banner in Bannerlord 1.5.7. War Sails adds two effects when its reward items are registered. The assembled item keeps its level-one anti-cavalry definition for the quest, inventory and equipment rules. In combat that family uses the tier-three value of +30%, which includes the original +10% benefit in the same effect.

These are factors on the named native calculation. Perks, equipment, clamping and downstream formulae can change the final observed damage or movement.

| Effect | Factor | Native application |
| --- | ---: | --- |
| Melee damage | +15% | Attacking formation, applicable melee strikes |
| Melee damage against mounted troops | +30% | Additional attacker factor when the native mounted-target melee check passes |
| Ranged damage | +8% | Applicable attacks from the attacking formation |
| Ranged accuracy penalty | −8% | Weapon inaccuracy in the native ranged weapon-stat branch |
| Charge damage dealt | +30% | Charging rider's formation in the native charge branch |
| Morale loss | −30% | Affected formation's maximum morale loss after incapacitation or panic |
| Melee attack damage taken | −15% | Defending formation in the native melee damage-reduction branch |
| Ranged attack damage taken | −15% | Defending formation in the native ranged damage-reduction branch |
| Shield damage taken | −30% | Defending formation in the shield damage calculation |
| Troop movement speed | +30% | Agent max speed multiplier from the human agent stat calculation |
| Mount movement speed | +10% | Mount speed calculation using the rider's formation. The native formula and RBM weight adjustment remain in effect. |
| Charge damage taken (War Sails) | −30% | Defending formation in the native charge branch |
| Infantry melee morale gain (War Sails) | +30% | Inflicting side's maximum morale gain after a qualifying incapacitation by an infantry-class melee attacker |

Native factors in the same accumulator add before application. The melee and anti-cavalry entries contribute +45 percentage points when both qualify. Opposing +30% charge dealt and −30% charge taken in the same accumulator cancel. Separately calculated attack amplification, damage reduction, shield damage and morale loss/gain keep their native composition. Formation or party-wide final percentages depend on the actual combat event.

Native formation resolution supplies one active banner component. There must be at least one eligible bearer holding that formation's banner. An AI bearer must belong to the formation. The campaign bearer model permits a player-controlled same-team holder across formations within the banner's native ownership rules. There is a separate native minimum of two troops for normal campaign bearer assignment. The banner on the ground contributes no effect when the last eligible bearer drops it. Picking it up restores the same native eligibility check. Additional qualifying bearers keep the banner active as a boolean. Each lookup still supplies one component.

The tier-three items come from the culture and level-based banner reward pool. Native acquisition includes loot from eligible defeated leaders and rewards for qualifying sieges at matching wall tier. Story Mode filters the four quest items from the generic reward pool and gates the general pool on tutorial completion. The three fragments and the excluded campaign map standard retain their existing definitions. The combined effects apply only to the assembled item. Hero equipment, item identities, meshes, save data, crafting, loot, and assignment stay under native control.

The combat hook changes the banner operand at the audited effect call sites in both native accumulators. Campaign naval damage, morale and stats use the corresponding Sandbox paths through the naval models. Custom-battle consumers are covered when they receive the assembled item and resolve the relevant reward items. Campaign quest availability and custom-battle item selection stay native. The installed RBM mount calculation recomputes mount speed in a postfix using its own accumulator. Both audited RBM paths receive the same source selection. The naval custom-battle hook and each RBM hook use independent patch owners. If a loaded optional assembly changes its expected call sites, its own hook is rolled back and the log identifies the failed owner. Campaign combat and the other hooks stay active.

Inventory comparison, item hover and the order-of-battle tooltip use the same source selection as combat. Each surface installs independently and falls back to native display on an installation failure. Values are signed, and the War Sails morale label reflects the native morale-gain channel. The list uses effect names and exact signed values independently of native description strings.

## Native acceptance after pre-build review

1. Compare the assembled banner with no banner, a tier-one anti-cavalry banner, the strongest individual reward banners, and an unmodified quest fragment. Observe one actual accumulator contribution per effect. For controlled base 100 with other applicable factors zero, expect 115 for the general melee amplifier and 145 for the combined melee amplifier against mounted targets. Verify separate damage reductions, including shield hits.
2. Exercise ranged hit damage and weapon inaccuracy independently, rider charge and riderless collision contexts, mounted and foot movement, and qualifying melee and excluded nonmelee morale events. Verify both input sides of the affected/affector tuple.
3. Set up two allied formations and an enemy. Assign the assembled banner to one captain. Observe live eligibility, multiple bearers, the native troop minimum, death/drop, reassignment, and pickup. Verify the effect counts and original item identity before and after. Check the player-holder exception and the AI cross-formation restriction.
4. Repeat the applicable native tests on disposable campaigns with War Sails disabled and enabled. In War Sails verify a charge against its tier-three defensive banner, the morale gain on qualifying infantry melee, and a naval battle using the campaign model. Compare mount speed with and without the installed RBM profile.
5. Compare inventory hover, comparison in both directions and order-of-battle text. Inspect the longest War Sails list at common UI scales, including gamepad focus. Reload a disposable save with the assembled banner equipped. Confirm native assembly, quest transfer and subsequent equipment use still work.
6. Use the reviewed patch's exact path plan before building. Treat runtime arithmetic, patch coexistence with other enabled mods, and tooltip layout as acceptance items.
