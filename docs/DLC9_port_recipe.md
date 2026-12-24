# DLC9 port recipe: QuickRepair and LoadSaveLoadout

Derived from a three-way structural diff (DLC6 base vs. DLC6 mod override vs. DLC9 base) of the uasset
graphs (nodes keyed by NodeGuid, wires decoded from pin data). Reports were generated with `Tools/uasset_diff` (`report` / `splice`)
for each overridden asset.

General method: start from the **DLC9** `/Game` asset (the editor's current live Content), then copy
the mod's additions over from the **old override**, opened read-only as a reference copy.

## 0. Stage reference copies (remove before packaging)

Copy each old override into its plugin's Content under `_DLC6Ref` (the file name stays the same, only the
mount changes):

- `Plugins/QuickRepair/ModOverride/UI/FrontEnd/MechManagement/MechManagementScreen.uasset`
  -> `Plugins/QuickRepair/Content/_DLC6Ref/MechManagementScreen.uasset`
- `Plugins/LoadSaveLoadout/ModOverride/UI/FrontEnd/Mechlab/MechlabWidget.uasset`
  -> `Plugins/LoadSaveLoadout/Content/_DLC6Ref/MechlabWidget.uasset`

The reference copies will show compile errors against DLC9. Ignore them: they're only a source to copy from.
**Never save them.**

---

## 1. QuickRepair: `/Game/UI/FrontEnd/MechManagement/MechManagementScreen`

Verified: DLC9's graphs are identical to DLC6's (same 1761 nodes and 1976 wires), with only these exceptions:
8 `CreateWidget` nodes gained `InputPriority = 1000`, and `SetMechSlotHeight` changed a constant from 530 to 330.
All other DLC9 changes are in the Designer layout. Because of that, it's safe to **replace whole graphs**.

1. **Designer**: in `HorizontalBox_1` (now inside `CalloutSwitcher`), add a `CalloutButton` (`/Game/UI/Components/CalloutButton`)
   as the **first** child, before `RepairMechButton`.
   - Name: `QuickRepairButton`, Is Variable: on
   - Action Name: `Quick Repair`
   - Keyboard Action Key: `SpaceBar` (nothing else in the bar uses it)
   - On Activate Audio Event: `UI_AllMenus_Select`
   - Slot: leave the defaults
2. **Function `UpdateRepairButtonState`**: delete it in the new asset. In the reference asset's My Blueprint panel, right-click
   the function > Copy, then in the new asset right-click Functions > Paste Function. Make sure it keeps the name `UpdateRepairButtonState`.
3. **EventGraph**: in the new asset, select all and delete. In the reference asset's EventGraph, select all, copy, and paste into the new asset.
4. Re-apply DLC9's two EventGraph pin changes: on both `Create Widget` nodes below, set `Input Priority = 1000`:
   - near (1344, 2400): `MechOverflowDialogWidget`
   - near (2160, 4880): `MechlabWorkOrderWidget`
   (The other 6 `InputPriority` nodes and `SetMechSlotHeight` live in graphs you didn't touch.)
5. Compile, save, and confirm the `QuickRepair` manifest entry still lists this asset.

## 2. LoadSaveLoadout: `/Game/UI/FrontEnd/Mechlab/MechlabWidget`

DLC9 reworked this widget (equip panel, tooltips, callout bar). None of the DLC9 changes overlap the mod's
splice points, and every reference the mod's nodes make (Blueprint members, widget variables, function locals) resolves in DLC9.

1. **Designer**: DLC9 moved the callouts from `HorizontalBox_1` to `CalloutBarSwitcher > StandardCallouts`. Add two
   `CalloutButton`s to `StandardCallouts` immediately **after** `SaveLoadoutCallout`:

   | Name | Action Name | Action Key | Keyboard Key | Visibility | Slot Padding |
   |---|---|---|---|---|---|
   | `SaveLoadoutCampaignCallout` | SAVE LOADOUT | Gamepad_LeftTrigger | Q | Collapsed | Right 10 |
   | `LoadLoadoutCampaignCallout` | LOAD LOADOUT | Gamepad_RightTrigger | E | Collapsed | Right 10 |

   Both: Is Variable on, On Activate Audio Event `UI_AllMenus_Select`. The bindings are the same as under DLC6.
   (Skip the mod's hidden `Image_0` / `MechLab_96dpi_OK`. It was a layout reference image.)
2. **Functions**: copy and paste these 5 from the reference asset (My Blueprint > Copy / Paste Function), in this order:
   `GetEquipmentDataForSlot`, `GetWeaponDataForHardpoint`, `GetDefaultLoadout`, `Set Modified Loadout`,
   `UpdateSaveLoadoutButtonState`. Their locals and parameters come along with them.
3. **EventGraph, self-contained block**: in the reference asset, select the two comment boxes **"Campaign Save"** (-48, 16864)
   and **"Default Loadout flow"** (368, 17648) together with every node inside them (38 nodes). Don't use a marquee below y=18050,
   because the base `WeaponGroupingScreen` nodes start at (-48, 18096). Paste into empty space in the new EventGraph.
4. **EventGraph, 3 splices.** The base nodes are at the same positions in DLC9. Copy the listed mod nodes from the same
   coordinates in the reference asset.
   - **a. Revert button gating** near (11136, 2384): copy `AreLoadoutsDifferent` (11360, 2400) plus its 3 getters
     (`MechlabMechanic` (10832, 2448), `CurrentMechLoadout` (11056, 2448), `ModifiedMechLoadout` (11056, 2480)).
     Rewire: `SpawnMech.then` and the reroute `Knot` (10224, 2432) go to `AreLoadoutsDifferent.exec`.
     `AreLoadoutsDifferent.then` goes to `SetIsEnabled(Revert_BTN).exec`. `ReturnValue` goes to `bInIsEnabled`.
   - **b.** Between `UpdateConfirmWorkOrderButtonState` (8976, 2080) and `MechLabStatsPanelWidget.UpdateData` (9392, 2080):
     insert `UpdateSaveLoadoutButtonState` (old (9328, 2080)).
   - **c.** Between `SetAllVisibility(SaveLoadoutCallout)` (6304, 2672) and `ScreenNavigator.UpdateFocusedWidget` (6608, 2672):
     insert this chain: `SetAllVisibility(SaveLoadoutCampaignCallout, Collapsed)` (6624, 2672), then
     `SetAllVisibility(LoadLoadoutCampaignCallout, Collapsed)` (6944, 2672), then `UpdateSaveLoadoutButtonState` (7264, 2672).
     Their getters are at y=2816. Move `UpdateFocusedWidget` right to make room.
5. Compile, save.

`LoadMechSelectDialogBox` (the mod's own asset) needs no edits. All its references resolve in DLC9.
Recompile it once anyway, to catch any native signature changes. Native classes couldn't be checked offline.

## 3. Wrap up

- Delete both `Content/_DLC6Ref` folders.
- Package each mod. Bump `version` / `buildNumber` in `mod.json`.
- Commit the DLC9 baseline in `D:\source\Repos\MechWarrior5Editor`, so that next time the diff starts from DLC9.
