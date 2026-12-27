# MW5 Mercs mods

Two UI mods for MechWarrior 5: Mercenaries, and the tooling that ports them to new game versions.

| Mod | What it does | Nexus |
| --- | --- | --- |
| [QuickRepair](Plugins/QuickRepair) | Repairs a 'mech's armor and structure in one press. | [812](https://www.nexusmods.com/mechwarrior5mercenaries/mods/812) |
| [LoadSaveLoadout](Plugins/LoadSaveLoadout) | Saves and loads 'mech loadouts in the career MechLab. | [817](https://www.nexusmods.com/mechwarrior5mercenaries/mods/817) |

The current target is DLC9, *Ashes & Ascension* (game version 1.16.405, editor version 1.16.76).

## The mods

### QuickRepair

Adds a **QUICK REPAIR** button (keyboard: Space) to the BATTLEMECHS screen. It queues the repair work order at once,
without the work order dialog.

The button is enabled only when the selected 'mech needs nothing but armor and structure: no destroyed weapons or
equipment, no invalid hardpoints, and no work order already in progress.

Overrides `/Game/UI/FrontEnd/MechManagement/MechManagementScreen`.

### LoadSaveLoadout

Adds **SAVE LOADOUT** (Q, left trigger) and **LOAD LOADOUT** (E, right trigger) to the career MechLab.

- Saving requires a 'mech at full health. Loadouts go into the game's saved-'mech list, the one Instant Action uses.
- Loading offers stock and saved loadouts for the current 'mech type, and lets you delete saved ones.
- A loaded loadout is a pending change. Nothing is spent until you start the work order, and REVERT undoes it.
- A weapon or piece of equipment you don't have a healthy copy of shows up as destroyed in its slot.

Overrides `/Game/UI/FrontEnd/Mechlab/MechlabWidget` and adds `LoadMechSelectDialogBox`.

### Compatibility

Each mod replaces a whole vanilla widget, so it conflicts with any other mod that replaces the same one. Load order
decides which wins.

## Repository layout

| Path | Contents |
| --- | --- |
| `Plugins/<mod>/` | Mod plugins, as the MW5 editor expects them. |
| `Plugins/<mod>/ModOverride/` | Modified copies of vanilla assets, at their `/Game` paths. |
| `Plugins/<mod>/Content/` | Assets that belong to the mod. |
| `Tools/ModPort/` | C# tool that moves a mod's edits onto a new version of a vanilla asset. |
| `Tools/NexusPublish/` | Python script that publishes releases to Nexus Mods. |
| `docs/nexus/` | Nexus page descriptions, in BBCode. |
| `docs/test-plan.md` | [In-game test plan](docs/test-plan.md). |
| `Reference/` | Private submodule of vanilla assets. See below. |

## Why porting is needed

A mod override is a full copy of a vanilla Blueprint plus the mod's edits. When a DLC or patch changes that
Blueprint, the old override silently reverts the change, and it can break outright.

Porting is a three-way merge of binary assets:

| Name | Asset |
| --- | --- |
| base | The vanilla asset the override was built on. |
| mod | The current override. |
| new base | The vanilla asset after the update. |

ModPort finds what changed from *base* to *mod* and applies it to *new base*. It matches graph nodes by `NodeGuid`
and reports anything that both the mod and the update changed.

## Vanilla asset baselines

The *base* asset has to be captured before the editor updates over it. Vanilla assets are PGI's Licensed Materials
and can't be redistributed, so they aren't in this repository.

### The private reference repository

The maintainer keeps them in `MW5Mercs_Reference`, a private repository mounted here as the `Reference/` submodule,
so that each commit of the mods pins the vanilla assets they were built against. **Other people can't fetch it.** It
is marked `update = none`, so ordinary clones and `git submodule update --init` skip it. With access:

```sh
git submodule update --init --checkout Reference
```

It holds:

- `Content/`, a mirror of the editor's `MW5Mercs/Content` for the packages listed in `paths.txt`: the overridden
  assets and their direct `/Game` dependencies. Assets are stored with Git LFS.
- One commit per game version, with `Game-Version`, `Project-Version`, `Content` and `GOG-Build` trailers.
- `tools/sync/`, which records a new snapshot.

To compare a vanilla asset across versions, extract both and diff them. `--filters` fetches the real file instead of
the LFS pointer:

```sh
git -C Reference log --format='%h %s'
git -C Reference cat-file --filters <old>:Content/<path>.uasset > old.uasset
git -C Reference cat-file --filters <new>:Content/<path>.uasset > new.uasset
dotnet run --project Tools/ModPort/src/ModPort.Cli -c Release -- diff old.uasset new.uasset
```

### Without access

Keep your own baselines. **Before** updating the editor, copy the vanilla version of every asset you override from
`<editor>/MW5Mercs/Content` to a safe place, ideally a private repository with one commit per game version.

## Building ModPort

Requirements: the .NET 10 SDK and, for the reference repository, Git LFS.

```sh
git submodule update --init Tools/ModPort/extern/UAssetAPI
dotnet build Tools/ModPort/ModPort.slnx -c Release
```

The round-trip tests need real assets, and skip without them:

```sh
MODPORT_CORPUS="$PWD/Reference/Content" dotnet test --solution Tools/ModPort/ModPort.slnx -c Release
```

| Command | Purpose |
| --- | --- |
| `verify <file-or-dir>...` | Checks that assets and their graph pins round-trip byte for byte. |
| `diff <base> <mod>` | Lists what differs. `MODPORT_VERBOSE=1` shows values, `MODPORT_SIG=1` shows node classes and positions. |
| `port <base> <mod> <newbase> <out>` | Merges the mod's edits into the new base. |
| `retarget <in> <out> <widget>=<panel>[@<after>]...` | Moves widgets to another panel, optionally after a given sibling. |
| `keys <asset>` | Lists each export and the key it's matched by. |
| `dump <asset> [<out.json>]` | Writes the asset's editable objects, with graph pins decoded, as JSON to read or text diff. |

A dump holds the asset's content. Don't commit dumps of vanilla assets to a public repository.
`Model`-based commands (`diff`, `port`, `dump`) reject an asset whose graphs reuse a `NodeGuid`, which a few vanilla
widgets do (`MechToolTip`, for one).

## Third-party tools

| Tool | Used by | Why | How it's obtained |
| --- | --- | --- | --- |
| [UAssetAPI](https://github.com/atenfyr/UAssetAPI) (MIT) | ModPort | Reads and writes `.uasset` files. | Submodule, pinned. |
| [Newtonsoft.Json](https://www.newtonsoft.com/json) | ModPort, UAssetAPI | Compares and dumps values as JSON. | NuGet. |
| [ZstdSharp](https://github.com/oleg-st/ZstdSharp) | UAssetAPI | Compression. | NuGet. |
| [xUnit](https://xunit.net) | ModPort tests | Test runner. | NuGet. |
| MW5 Mod Editor (UE 4.26) | Everything | Compiles, saves and packages the mods. | Epic Games Launcher. |

The reference repository's sync tool uses [uv](https://docs.astral.sh/uv/) and GitPython, and stores assets with Git LFS.

## Porting to a new version (for example, DLC10)

In these steps, `modport` means `dotnet run --project Tools/ModPort/src/ModPort.Cli -c Release --`, and `<editor>`
is the MW5 Mod Editor install directory. The mods' plugin folders are linked into `<editor>/MW5Mercs/Plugins`.

### 1. Capture baselines

Check that the last baseline matches the version the current overrides were built on (DLC9 for a DLC10 port). Then
update the editor through its launcher, and record the new vanilla assets:

```sh
git -C Reference switch main    # a submodule checkout starts detached
cd Reference/tools/sync
uv run sync.py dir "<editor>/MW5Mercs/Content" --title "DLC10 baseline" \
    --game-version <x.y.z> --project-version <x.y.z> --content DLC10 --gog-build <x.y.z>
```

`--game-version` is the editor's version, which it writes into `gameVersion` in a mod's `mod.json`. The project
version is in `Config/DefaultGame.ini`. If the game's format changed, first run `modport verify
<editor>/MW5Mercs/Content/UI` and fix any failures before porting. A new engine version would also need a UAssetAPI
update.

### 2. Port each override

For each row, extract the previous baseline, then merge:

| Mod | `<asset>` |
| --- | --- |
| QuickRepair | `UI/FrontEnd/MechManagement/MechManagementScreen.uasset` |
| LoadSaveLoadout | `UI/FrontEnd/Mechlab/MechlabWidget.uasset` |

```sh
git -C Reference cat-file --filters <dlc9-commit>:Content/<asset> > base.uasset
modport port base.uasset Plugins/<mod>/ModOverride/<asset> <editor>/MW5Mercs/Content/<asset> ported.uasset
```

Read the output:

| Exit code | Meaning |
| --- | --- |
| 0 | Clean. |
| 1 | Written, with `CONFLICT` or `REVIEW` lines. Resolve each one. A conflict keeps one side only. |
| 2 | Not written: the result was internally inconsistent. This is a tool bug. |

Copy `ported.uasset` over the override. The old version stays in git.

### 3. Fix the layout

The merge keeps each added widget in the panel it was in. If the update moved the stock widgets to another panel, move
the mod's widgets after them. The DLC9 port needed this:

```sh
modport retarget ported.uasset fixed.uasset \
    SaveLoadoutCampaignCallout=StandardCallouts@SaveLoadoutCallout \
    LoadLoadoutCampaignCallout=StandardCallouts@SaveLoadoutCampaignCallout
```

### 4. Compile headless

Put the asset to check in `<editor>/MW5Mercs/Saved/ModPort/whitelist.txt`:

```text
/Game/UI/FrontEnd/Mechlab/MechlabWidget.MechlabWidget
```

The editor applies `ModOverride` only for the active mod, the plugin folder that holds `ActiveMod.txt`. Without it
you compile the vanilla asset and learn nothing. Check that the log's `Compile of ...` line names `/ModOverride/`.

```sh
<editor>/Engine/Binaries/Win64/UE4Editor-Cmd.exe <editor>/MW5Mercs/MW5Mercs.uproject \
    -run=CompileAllBlueprints -WhitelistFile=Saved/ModPort/whitelist.txt \
    -unattended -nopause -nosplash -abslog=<log-file>
```

The exit code is the number of errors. Don't add `-NoShaderCompile`: the editor crashes on startup with it. Repeat
with the other mod active.

### 5. Finish in the editor

1. Open each asset, check the layout in the Designer, compile and save. The headless compile saves nothing.
2. Package each mod and bump `version` and `buildNumber` in `mod.json`. Then set `gameVersion` to the version of the
   *game* you tested with (the main menu, or `gameVersion` in the game's `Mods/modlist.json`), not the editor's, which
   the editor fills in. The game doesn't check it; it tells users what the mod was released for.
3. Run the [test plan](docs/test-plan.md).
4. Push the new commit in `Reference`, commit its new pin together with the overrides, then [publish](#publishing-to-nexus-mods).

## Publishing to Nexus Mods

[publish.py](Tools/NexusPublish/publish.py) uploads a new file version, adds its changelog entry and updates the page
description, through the [Nexus Mods v3 API](https://api.nexusmods.com/openapi.yaml). It needs Python 3.10 or later
and no other packages.

1. Create a personal API key in your Nexus account settings and set it as `NEXUSMODS_API_KEY`.
2. Zip each installed mod as `<mod>-<version>.zip`, containing `<mod>/mod.json`, `<mod>/Paks/<mod>.pak` and
   `<mod>/Resources/Icon128.png`. The script looks in `../<repository folder>.release/`, or in `--release-dir`.
3. Edit `docs/nexus/<mod>.bbcode`. If the page was edited on the website, run `publish.py pull` first.
4. Preview, then publish:

   ```sh
   python Tools/NexusPublish/publish.py publish --note "Updated for DLC10 (game x.y.z)."
   python Tools/NexusPublish/publish.py publish --note "Updated for DLC10 (game x.y.z)." --apply
   ```

The version and the Nexus page come from `version` and `authorURL` in `mod.json`. Add mod names after `publish` to
limit the run. A run can be repeated: a version that is already published is not uploaded again.

## License

The code and documentation are under the [MIT License](LICENSE).

The MIT License doesn't cover the assets under `Plugins/*/ModOverride/`, or other content taken from the game. Those
are modified Licensed Materials of Piranha Games and stay under the MW5 Mod Editor EULA, which allows distributing
them only free of charge and for use with the game. `Tools/ModPort/extern/UAssetAPI` has its own license.
