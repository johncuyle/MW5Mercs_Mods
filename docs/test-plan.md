# In-game test plan: QuickRepair and LoadSaveLoadout

Manual test plan for the two mods on a live game install. Run it after every port to a new game version, and before
publishing to Nexus.

Each case lists what to set up, what to do and what should happen. "Expected" comes from the mods' Blueprint graphs as
ported to DLC9, not from memory of how the mods behaved before. Where the graph doesn't settle a point, the case says
so and asks you to record what happens.

## Recording results

Copy the results table at the end into the PR or release notes, and fill in one row per case:

- `PASS`: behaves as expected.
- `FAIL`: add what happened. A crash, a hang or a corrupted save fails the whole run.
- `NOTE`: works, but something is worth recording, such as an open question answered or a layout oddity.
- `SKIP`: couldn't be set up. Say why.

Record the game version (main menu, bottom corner), the DLC owned and the mod `version` / `buildNumber`.

## 0. Vanilla baseline (no mods)

Run this phase on an unmodded game first. It records the stock behaviour that the mods' checks are compared against,
so that a vanilla quirk isn't logged as a mod bug.

| ID | Steps | Record |
| --- | --- | --- |
| V-1 | Career: open BATTLEMECHS (`MechManagementScreen`) and select a damaged mech. | The callout bar's buttons, their order, and their keyboard and gamepad keys. Whether REPAIR is enabled. |
| V-2 | Same screen: select an undamaged mech, then an empty slot. | Which buttons are enabled for each. |
| V-3 | Find a situation where vanilla REPAIR is disabled for a damaged mech (for example, away from an industrial hub, or with the mech already in a work order). | The situation, and whether REPAIR ALL is also disabled. QuickRepair uses the same `bInCluster` flag as REPAIR (see Q-12). |
| V-4 | Press REPAIR on an armor-only damaged mech and confirm. | The work order's cost and days. Q-1 compares against this. |
| V-5 | Career: open the MechLab on a mech. | The callout bar (`StandardCallouts`): buttons, order and keys. Is Space, Q or E bound to anything? |
| V-6 | Instant Action: open the MechLab. | Whether the stock SAVE LOADOUT callout shows, and where saved mechs appear afterwards. |
| V-7 | Instant Action: save a custom mech. | Whether a naming dialog appears. Where the saved mech is listed afterwards. |

## 1. Install

| ID | Steps | Expected |
| --- | --- | --- |
| I-1 | Package both mods from the editor (Package Mod). Install them into the game's `Mods` folder. | Each mod folder holds `mod.json` and a `.pak`. |
| I-2 | Start the game. Open the mod list (MODS on the main menu). | Both mods are listed and enabled. The game version shown for each mod doesn't trigger an "outdated" warning. |
| I-3 | Load an existing career save made without the mods. | Loads normally. No error dialog. |
| I-4 | In the **editor**, open each overridden asset and check the log at `%LOCALAPPDATA%\MW5Mercs\Saved\Logs\MW5Mercs.log`. The game itself is a shipping build and writes no log. | No load errors or Blueprint errors for either asset. |

## 2. QuickRepair

QuickRepair adds a QUICK REPAIR callout (keyboard: Space) as the first button in the BATTLEMECHS screen's callout bar.
Pressing it repairs the selected mech's armor and structure and queues the work order immediately, skipping the work
order dialog.

### How QuickRepair decides

The button is enabled only when **all** of these hold for the selected mech:

1. The screen's mechanic is valid, and the mech's current loadout is valid (`IsLoadoutValid`).
2. It isn't at full health and armor (`IsFullHealthAndArmor` is false).
3. It has no invalid hardpoints (`HasInvalidHardpoints` is false).
4. It has no destroyed weapons or equipment (`HasDestroyedWeaponsOrEquipment` is false).
5. It isn't already being refit (`IsMechCurrentlyBeingRefit` is false).
6. The selection is a real mech (`IsValidItemId`), and `bInCluster` is true. Vanilla REPAIR uses the same flag.

On activation it:

1. Calls `Repair` on the mech's modified loadout with `bRepairDestroyedEquipment = false`.
2. Updates the screen.
3. If the work order dialog is open, closes it. Otherwise it calls `ConfirmWorkOrder`.
4. If that succeeds, refreshes the mech's storage slot and the screen.

### QuickRepair golden path

| ID | Setup | Steps | Expected |
| --- | --- | --- | --- |
| Q-1 | Mech with armor damage only. | Select it. Press QUICK REPAIR. | Button enabled before the press. A work order is queued with no dialog. Cost and days match V-4. The mech shows as under repair, and the button disables. |
| Q-2 | Mech with structure damage only, armor intact. To set this up, take damage and then reinstall full armor in the MechLab without repairing. If that isn't possible, record SKIP. | Same as Q-1. | Enabled. Structure fully repaired after the work order completes. |
| Q-3 | Mech with armor and structure damage in several locations, front and rear. | Same as Q-1. | Enabled. Every location fully repaired, front and rear armor included. |
| Q-4 | Q-1 work order queued. | Let game time pass until it completes. | Mech at full health and armor. Button disabled for it. |
| Q-5 | — | Use Space instead of clicking. | Same result as Q-1. |
| Q-6 | Gamepad connected. | Look at the QUICK REPAIR callout with gamepad input active. | Record what it shows. The port recipe set only a keyboard key, so a missing gamepad glyph is expected. Record it, but don't fail on it. |
| Q-7 | — | Look at the callout bar. | QUICK REPAIR is first, before REPAIR, styled like the stock buttons, with no overlap or clipping at 1080p and at your usual resolution. |

### Disabled states

| ID | Setup | Expected |
| --- | --- | --- |
| Q-10 | Undamaged mech. | Disabled. |
| Q-11 | Empty storage slot, or nothing selected. | Disabled. No crash on pressing Space. |
| Q-12 | Damaged mech in a V-3 situation where vanilla REPAIR is disabled. | QUICK REPAIR is disabled too. It should never be enabled when vanilla REPAIR is disabled for an armor/structure-only mech. |
| Q-13 | Damaged mech already in a work order (refit or repair queued). | Disabled. |
| Q-14 | Mech with one destroyed weapon, plus armor damage. | Disabled. Vanilla REPAIR still works. |
| Q-15 | Mech with destroyed equipment (heat sink, jump jet, ammo, upgrade), plus armor damage. | Disabled. |
| Q-16 | Mech with a destroyed arm or side torso that held weapons or equipment. | Disabled, because the contents count as destroyed. |
| Q-17 | Mech with an invalid loadout (for example over tonnage, or a weapon in a hardpoint it doesn't fit), if the game allows saving one. | Disabled. |

### Edge cases

| ID | Setup | Steps | Expected |
| --- | --- | --- | --- |
| Q-20 | Mech with a destroyed location (arm or side torso) that held **nothing**: an empty arm. | Select it. | Undetermined: nothing is "destroyed equipment", so the button may enable. If it enables, press it and check that the location's structure is restored when the work order completes. Record what happens. |
| Q-21 | — | Leave the MechLab with unsaved changes, then open BATTLEMECHS. | Leaving the MechLab discards pending changes, so QUICK REPAIR can't pick them up. Starting work queues them, which disables the button. |
| Q-22 | Not enough C-Bills for the repair. | Press QUICK REPAIR. | No work order is queued and nothing crashes. Then open the MechLab on that mech: it shouldn't show a repaired loadout as pending changes. Record what it shows, and whether REVERT clears it. |
| Q-23 | — | Press REPAIR so the work order dialog opens. Press Space, which is also the dialog's QUEUE key. | Record which button gets the key. Expected: the dialog queues one work order, as in vanilla. If QUICK REPAIR takes it instead, the graph closes the dialog and queues **nothing**. Either way, never two work orders. |
| Q-24 | Two damaged mechs. | Quick repair the first, select the second, quick repair again. | Two separate work orders, each on the right mech. |
| Q-25 | — | Quick repair a mech, then press REPAIR ALL. | REPAIR ALL ignores the mech already under repair, or the totals are right. No duplicate work order. |
| Q-26 | — | Press REPAIR ALL, then select a mech it queued. | QUICK REPAIR disabled. |
| Q-27 | Quick repair queued. | Cancel the work order from the work order queue. | Refund as for a vanilla repair. Mech back to its damaged state. QUICK REPAIR enabled again. |
| Q-28 | Damaged mech bought from the market or taken as salvage. | Quick repair it. | Behaves like Q-1 or Q-14, depending on its damage. |
| Q-29 | — | Quick repair, save the career, quit to desktop, reload. | Work order still queued with the same remaining time. No load errors. |
| Q-30 | Mechs in a lance (drop) slot and mechs in storage. | Quick repair one of each. | Both work. |
| Q-31 | — | Press Space several times quickly on one damaged mech. | One work order only. |

## 3. LoadSaveLoadout

LoadSaveLoadout adds two callouts to the career MechLab's callout bar (`StandardCallouts`), right after the stock SAVE
LOADOUT callout:

- SAVE LOADOUT (keyboard: Q, gamepad: left trigger).
- LOAD LOADOUT (keyboard: E, gamepad: right trigger).

Saved loadouts use the game's own saved-mech list, the same one Instant Action uses (tag `Unit.Usage.InstantAction`).

### How LoadSaveLoadout decides

- **Visibility.** In the Instant Action MechLab, the stock SAVE LOADOUT shows and the mod collapses both of its
  callouts. In the career MechLab, the graph doesn't show where the two callouts are made visible: both are Collapsed in
  the Designer and only ever set Collapsed in the EventGraph. The published DLC6 build is the same. L-1 settles it.
- **Save is enabled** only when the mech is at full health and armor and has no destroyed weapons or equipment.
  Pressing it re-checks that, then calls the stock `SaveMechLoadout`.
- **Load** opens the mod's `LoadMechSelectDialogBox`, filtered to the current mech's `MechType`. The dialog has tabs:
  stock (asset) mechs and saved mechs. It pages, shows tooltips, and can delete a saved mech after a confirmation
  dialog. Picking a loadout runs `Set Modified Loadout`:
  1. Stops if the loadout isn't valid.
  2. Strips the mech (`StripMech`), returning its parts to inventory.
  3. Copies front and rear armor per location, and the weapon groups.
  4. For each hardpoint, takes a **healthy** weapon of the same type from inventory, reserves it and installs it. If
     there isn't one, it installs a **destroyed** placeholder.
  5. Does the same for each equipment slot.
  6. Calls `Repair` (armor and structure only), sets the result as the modified loadout and calls `LoadoutChanged`.

  Nothing is spent until you START WORK. REVERT is enabled whenever the current and modified loadouts differ
  (`AreLoadoutsDifferent`).
- The "Default Loadout flow" in the graph (reset to the stock loadout through a dialog) isn't wired to any button, so
  it isn't tested.

### LoadSaveLoadout golden path

| ID | Setup | Steps | Expected |
| --- | --- | --- | --- |
| L-1 | Career, undamaged mech. | Open the MechLab. | SAVE LOADOUT and LOAD LOADOUT show in the callout bar after the stock buttons (not in the old bottom-left `HorizontalBox_1` position). Labels, keys and spacing match the stock callouts. **If they don't show at all, stop and report:** see "Visibility" above. |
| L-2 | Career, undamaged mech with a customized loadout. | Press SAVE LOADOUT (and Q). | The stock save flow runs. Record whether it asks for a name. The loadout appears in the load dialog's saved tab (L-4), and in Instant Action's saved mechs. |
| L-3 | — | Press LOAD LOADOUT (and E). | The dialog opens over the MechLab with a selection sound. It lists only loadouts for this mech type. Tabs, paging and tooltips work. Closing it (BACK / Esc) returns to the MechLab with nothing changed. |
| L-4 | A saved loadout for this mech; every part it needs is in inventory, healthy. | Load it from the saved tab. | The MechLab shows the saved weapons, equipment, armor and weapon groups as pending changes. REVERT enabled. The work order cost reflects the refit. START WORK queues it. Once it completes, the mech matches the saved loadout exactly. |
| L-5 | Same mech. | Load the stock (asset) variant from the stock tab. | The mech is set up as the stock variant, using parts from inventory. |
| L-6 | L-4 pending. | Press REVERT. | Back to the current loadout. Reserved parts returned to inventory, with inventory counts as before the load. REVERT disabled. |
| L-7 | — | Load a loadout, START WORK, then cancel the work order from the queue. | Parts and C-Bills restored as for a vanilla refit cancel. |
| L-8 | — | Save a loadout, quit to desktop, restart, load it. | Still listed, and loads the same. |
| L-9 | — | Start or load a different career. Open LOAD LOADOUT. | Record whether saved loadouts carry across careers. The saved-mech list is expected to be per profile, not per save. |

### Save edge cases

| ID | Setup | Expected |
| --- | --- | --- |
| L-10 | Mech with armor or structure damage. | SAVE LOADOUT disabled. |
| L-11 | Mech with a destroyed weapon or piece of equipment. | SAVE LOADOUT disabled. |
| L-12 | Undamaged mech, then make unsaved MechLab edits. | Record whether SAVE LOADOUT saves the edited (pending) loadout or the current one. Record whether the button state updates as you edit. |
| L-13 | Save twice under the same name, if naming is offered. | Record whether it overwrites or duplicates. No crash. |
| L-14 | Save a loadout with empty hardpoints and partial armor. | Saves. Loading it later reproduces the empty hardpoints and partial armor. |

### Load edge cases: missing and damaged parts

These cover the broken-part substitution, the part of LSL with specific ordering requirements. When a part isn't in
inventory, the slot should show as destroyed (red) so that the shortfall is visible before START WORK.

| ID | Setup | Expected |
| --- | --- | --- |
| L-20 | A saved loadout uses a weapon you have **none** of in inventory. | That hardpoint gets a destroyed placeholder. Every other part installs normally. No crash. Record what START WORK does with a destroyed placeholder: whether it's blocked, warns, or charges for it. |
| L-21 | The loadout uses 3 of one weapon and inventory holds 2. | Two installed healthy, one destroyed placeholder. Inventory count 0 after the load. |
| L-22 | The only copies in inventory are **damaged or destroyed**. | Not used: placeholder installed instead, since only `Healthy` parts are taken. |
| L-23 | The loadout uses equipment (heat sinks, ammo, jump jets, upgrades) you don't have. | Destroyed placeholder in each missing slot, as in L-20. |
| L-24 | The current mech already carries parts the loadout needs, and inventory has none spare. | `StripMech` returns them first, so they're reused: no placeholder for parts the mech already had. |
| L-25 | The parts needed are only installed on **another** mech. | Not taken from the other mech. Placeholder installed. The other mech is unchanged. |
| L-26 | Load a loadout with missing parts, then REVERT. | The placeholders disappear. Reserved parts return. Inventory exactly as before. |
| L-27 | Load a loadout with missing parts. Buy the missing part from the market without leaving the MechLab, if possible, or leave and come back. Load again. | Now installs healthy. |
| L-28 | Load the same loadout twice in a row without reverting. | Same result as loading once. Inventory not double-reserved. |

### Load edge cases: mismatches and the dialog

| ID | Setup | Expected |
| --- | --- | --- |
| L-30 | You have saved loadouts for another variant of the same chassis, and for a different chassis. | Record what the dialog lists. It filters on `MechType`, and whether that is variant-level or chassis-level is undetermined. A different chassis must never be listed. |
| L-31 | If L-30 lists another variant: load a loadout whose hardpoints don't exist on this variant. | Either refused (invalid loadout, nothing happens) or the unfit parts are dropped. No crash, and no part placed in a hardpoint type it doesn't fit. Record which. |
| L-32 | No saved loadouts at all. | The saved tab is empty or disabled. The stock tab works. No crash. |
| L-33 | Enough saved loadouts to fill more than one page. | Paging works both ways. Page counter correct. |
| L-34 | — | Delete a saved loadout from the dialog. A confirmation dialog appears. Cancel keeps it. Confirm removes it, the list refreshes, and the mech in the MechLab is unchanged. |
| L-35 | Damaged mech: armor or structure damage, or destroyed parts. | Load a loadout. Armor and structure are repaired in the pending loadout (`Repair` runs). Destroyed parts are replaced only from healthy inventory. Record the work order cost. |
| L-36 | Gamepad. | Open the dialog, navigate, switch tabs, page, select and close with the gamepad only. Focus never gets lost. |
| L-37 | Dialog open. Press Q or E (the mod's own keys). | Nothing happens behind the dialog. No second dialog opens. |

### Regression checks on stock MechLab behaviour

DLC9 reworked this screen (equip panel, tooltips, callout bar). The port merged the mod into DLC9's version, so check
that the stock features still work with the mod installed.

| ID | Steps | Expected |
| --- | --- | --- |
| L-40 | Equip and unequip weapons and equipment by drag and by gamepad. Use the equip panel's sort and tool-tip callouts. | Same as vanilla. |
| L-41 | Open WEAPON GROUPS, change groups, close. | Works. Groups kept. |
| L-42 | Make changes, then use REVERT without the mod's load. | REVERT enabled only when something changed. It reverts. |
| L-43 | START WORK on an ordinary refit. | Work order dialog, cost and queueing the same as vanilla. |
| L-44 | Hover weapons and equipment, in the mech and in the equip panel. | DLC9 tooltips show, including weapon tooltips. |
| L-45 | Instant Action MechLab. | Stock SAVE LOADOUT behaves as in V-6. The mod's two callouts don't show. |
| L-46 | Open the MechLab from BATTLEMECHS, and from any other entry point the game has (for example after a mission). | Mod callouts behave the same from each. |

## 4. Both mods together

| ID | Steps | Expected |
| --- | --- | --- |
| B-1 | Load a loadout on a damaged mech (L-35) and go back to BATTLEMECHS without START WORK. | The pending loadout is discarded. QUICK REPAIR repairs the mech as it was. |
| B-2 | Quick repair a mech, then open it in the MechLab. | SAVE LOADOUT disabled while under repair, if the game allows opening the MechLab then. LOAD LOADOUT doesn't break the queued work order. |
| B-3 | Play a mission, take damage, return. Quick repair the lance. Load a saved loadout on one mech. | Full loop works end to end. |

## 5. Other mods

Nothing to test. A mod that overrides `MechlabWidget` or `MechManagementScreen` replaces the same whole widget, so
combining it with these mods breaks one or the other. List that on the Nexus page as a known incompatibility.

## Open questions to settle during the run

- What `bInCluster` means in practice (V-3, Q-12).
- What happens to an empty destroyed location (Q-20), and to destroyed placeholders at START WORK (L-20).

## Results

Run of 2026-12-26: game 1.16.405, LoadSaveLoadout 1.39, QuickRepair 1.09, keyboard and mouse.

| ID | Result | Notes |
| --- | --- | --- |
| V-1 | NOTE | Damaged 'mech. Bar: Q REPAIR 'MECH, A REPAIR ALL, E LOADOUT, 1 PAINT 'MECH, 2 UPGRADES, 3 WEAPON GROUPS, Esc RETURN TO HANGAR. All enabled. Gamepad keys not recorded. |
| V-2 | NOTE | REPAIR 'MECH disabled; everything else enabled. Empty slot not recorded. |
| V-3 | NOTE | 'Mech already in a work order: REPAIR 'MECH, REPAIR ALL and LOADOUT all disabled. |
| V-4 | NOTE | SDR-5D on the old save, conflict zone system (+25% cost, +35% time). 7 structure (LA) and 40 armor, front and rear: 22,240 + 5,560 penalty = 27,800 C-Bills, 5 days. The dialog's QUEUE key is Space. Also a ready fixture for Q-3. |
| V-5 | NOTE | Space, Q and E aren't bound. Callout bar not recorded. |
| V-6 | PASS | Saved and loaded. Saved 'mechs appear in a separate Saved tab in Instant Action. |
| I-1 | PASS | Cooked and packed headless, not with Package Mod. LSL 1.39, QR 1.09. |
| I-2 | PASS | |
| I-3 | PASS | |
| I-4 | PASS | No game log. The headless editor compiles of both ported assets had 0 errors and 0 warnings. |
| Q-1 to Q-31 | PASS | All that could be run. Exceptions below. |
| Q-6 | SKIP | No controller. See issue 2. |
| Q-21 | SKIP | Can't happen: leaving the MechLab discards pending changes. |
| L-1 | PASS | Bar order: START WORK, SAVE LOADOUT, LOAD LOADOUT, BACK. Undamaged: both enabled. Damaged: save disabled, load enabled. |
| L-2 to L-11 | PASS | |
| L-12 | NOTE | Saves the pending loadout, not the current one. You can build several loadouts, load one, then start work. |
| L-13 | PASS | Prompts to overwrite, and overwrites. |
| L-14 | PASS | Partial armor is the normal case. Empty hardpoints save and load. |
| L-20, L-26, L-28 | PASS | |
| L-30 to L-32 | PASS | |
| L-34, L-35, L-37 | PASS | |
| L-36 | SKIP | No controller. |
| L-40 to L-46 | PASS | Those that could be checked. |
| B-1, B-2 | PASS | |
| B-3 | NOTE | Quick repair queues the work order, which disables LOADOUT, so the full loop isn't possible. Expected. |
