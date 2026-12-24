# uasset_diff

Three-way Blueprint diff for porting MW5 mod overrides (`ModOverride/...uasset`) across game updates.

A mod override is a full copy of a vanilla Blueprint plus the mod's edits. When a DLC or patch changes the
vanilla asset, the override silently reverts those changes. This tool works out exactly what the mod
changed (relative to the vanilla asset it was built on) and checks each change against what the update
changed. The output is a checklist you can re-apply in the editor, mostly by copy/paste from the old override.

It works on uncooked editor assets (the MW5 Mercs editor is UE 4.26.2) and decodes graph wiring from each
node's serialized pin data. UAssetAPI leaves that data as raw bytes. The decoder (`_lib/_edgraph.py`) follows
`UEdGraphPin::Serialize` / `FEdGraphPinType::Serialize` in the 4.26 engine source. Nodes are matched by `NodeGuid`,
not by export name, because the editor reuses the names of deleted nodes.

## Setup

1. Build [UAssetGUI](https://github.com/atenfyr/UAssetGUI) (`dotnet build UAssetGUI/UAssetGUI.csproj -c Release`; needs the .NET 10 SDK).
2. `uv sync` in this folder. There are no runtime dependencies; dev adds ruff.

## Usage

Dump the three versions of each overridden asset to JSON:

```sh
git -C <editor-snapshot-repo> show <old-commit>:MW5Mercs/Content/<path>.uasset > base.uasset
UAssetGUI tojson base.uasset base.json 4.26
UAssetGUI tojson <plugin>/ModOverride/<path>.uasset mod.json 4.26
UAssetGUI tojson <editor>/MW5Mercs/Content/<path>.uasset new.json 4.26
```

Then:

```sh
uv run python uasset_diff.py validate base.json mod.json new.json   # decoder self-test: expect 0 failed
uv run python uasset_diff.py report base.json mod.json new.json     # full three-way report
uv run python uasset_diff.py splice base.json mod.json new.json     # where mod nodes attach to base nodes
```

How to read `report`:

- **Graphs / Widget tree / Graph nodes added by mod**: what to bring across. Copy whole functions with My Blueprint >
  Copy / Paste Function (supported in 4.26). Copy node groups by selecting and pasting.
- **Wires added by mod**: lines flagged `[!]` touch a base node that the update removed or changed. Those need thought;
  everything else can be replayed mechanically.
- **Update summary**: if the graphs the mod touches are unchanged by the update, you can replace those graphs wholesale
  with the old override's copy.

`splice` lists the handful of rewires you have to make by hand. Each base node's position is given in the
*updated* asset, so you can find it.

Limitations: references to native (`/Script/...`) functions can't be checked offline, so compile in the editor to
catch signature changes. Text-history types beyond Base / Format / StringTable raise `ParseError` (none seen so far).

See `../../docs/DLC9_port_recipe.md` for a worked example (DLC6 to DLC9).
