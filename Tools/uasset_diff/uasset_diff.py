"""Three-way Blueprint diff for porting MW5 mod overrides across game updates.

Inputs are UAssetAPI JSON dumps (``UAssetGUI tojson <asset> <out.json> 4.26``) of:
  base  the vanilla asset the mod was built on (e.g. from the editor-snapshot repo's previous commit)
  mod   the mod's ModOverride copy
  new   the vanilla asset after the game update

Commands:
  report    what the mod changed vs. base, flagged against what the update changed
  splice    wires where mod nodes attach to base nodes, plus new-function signatures
  validate  parse every graph node's pin data in one or more dumps (decoder self-test)
"""
import argparse
import collections
import pathlib
import sys

import _lib

BP: type = _lib.blueprint.Blueprint


def report(base: BP, mod: BP, new: BP) -> list[str]:
    same = _lib.blueprint.same
    out: list[str] = []
    w = out.append

    w("## Variables")
    bv, mv, nv = base.variables(), mod.variables(), new.variables()
    w(f"mod: +{sorted(set(mv) - set(bv))} -{sorted(set(bv) - set(mv))}"
      f" ~{sorted(k for k in set(bv) & set(mv) if not same(bv[k], mv[k]))}")
    w(f"update: +{sorted(set(nv) - set(bv))} -{sorted(set(bv) - set(nv))}")

    w("\n## Graphs")
    bg, mg, ng = base.graphs(), mod.graphs(), new.graphs()
    out += [f"+ {k}: {g}" + ("   [!] also added by update" if (k, g) in ng else "") for k, g in sorted(mg - bg)]
    out += [f"- {k}: {g}" for k, g in sorted(bg - mg)]
    w(f"update: +{sorted(g for _, g in ng - bg)} -{sorted(g for _, g in bg - ng)}")

    w("\n## Widget tree")
    bw, mw, nw = base.widgets(), mod.widgets(), new.widgets()
    for p in sorted(set(mw) - set(bw)):
        w(f"+ [{mw[p][0]}] {p}")
        out += [f"      {k} = {v[:300]}" for k, v in mw[p][1].items()]
    out += [f"- [{bw[p][0]}] {p}" for p in sorted(set(bw) - set(mw))]
    for p in sorted(set(bw) & set(mw)):
        b, m = bw[p][1], mw[p][1]
        changed = sorted(k for k in set(b) | set(m) if not same(b.get(k), m.get(k)))
        if changed:
            w(f"~ [{mw[p][0]}] {p}")
            for k in changed:
                upd = "" if p not in nw or nw[p][1].get(k) == b.get(k) else f"   [!] update changed to {nw[p][1].get(k, '<absent>')[:200]}"
                w(f"      {k}: {b.get(k, '<absent>')[:200]}  ->  {m.get(k, '<absent>')[:200]}{upd}")
    w(f"update: +{len(set(nw) - set(bw))} -{len(set(bw) - set(nw))} ~{sum(1 for p in set(bw) & set(nw) if bw[p][1] != nw[p][1])}")
    out += [f"    update+ [{nw[p][0]}] {p}" for p in sorted(set(nw) - set(bw))]
    out += [f"    update- [{bw[p][0]}] {p}" for p in sorted(set(bw) - set(nw))]

    w("\n## Graph nodes added by mod")
    added = set(mod.nodes) - set(base.nodes)
    by_graph = collections.defaultdict(list)
    for k in added:
        by_graph[mod.nodes[k].graph].append(mod.nodes[k])
    for graph in sorted(by_graph):
        w(f"\n### {graph}: {len(by_graph[graph])}")
        for n in sorted(by_graph[graph], key=lambda n: n.pos):
            w(f"  + [{n.short}] {n.label} @{n.pos}")
            if defaults := n.pin_defaults():
                w(f"        defaults: {defaults}")
    out += [
        f"  - removed by mod: [{base.nodes[k].path}] {base.nodes[k].label}" + ("" if k in new.nodes else "   (also gone after update)")
        for k in sorted(set(base.nodes) - set(mod.nodes))
    ]

    w("\n## Wires added by mod")
    for a, b in sorted(mod.edges - base.edges):
        flags = "".join(
            f"   [!] base node {base.nodes[e.node].short} GONE after update" if e.node not in new.nodes
            else f"   [!] base node {base.nodes[e.node].short} CHANGED by update: {new.nodes[e.node].label}"
            for e in (a, b)
            if e.node in base.nodes and (e.node not in new.nodes or new.nodes[e.node].label != base.nodes[e.node].label)
        )
        w(f"  + {mod.describe(a, added)}  <->  {mod.describe(b, added)}{flags}")

    w("\n## Base wires removed by mod")
    out += [
        f"  - {base.describe(a)}  <->  {base.describe(b)}   "
        f"({'still present after update' if (a, b) in new.edges else '[!] NOT present after update'})"
        for a, b in sorted(base.edges - mod.edges)
    ]

    common = sorted(set(base.nodes) & set(mod.nodes))
    w("\n## Pin default changes on base nodes")
    out += [
        f"  ~ [{mod.nodes[k].path}] {mod.nodes[k].label}: {base.nodes[k].pin_defaults()} -> {mod.nodes[k].pin_defaults()}"
        for k in common
        if base.nodes[k].pin_defaults() != mod.nodes[k].pin_defaults()
    ]

    w("\n## Base node property changes by mod (excluding position)")
    strip = _lib.blueprint.strip_guids
    for k in common:
        bp, mp = base.nodes[k].props, mod.nodes[k].props
        diffs = [
            p for p in sorted(set(bp) | set(mp))
            if p not in ("NodePosX", "NodePosY", "NodeGuid") and strip(bp.get(p)) != strip(mp.get(p))
        ]
        if diffs:
            w(f"  ~ [{mod.nodes[k].path}] {mod.nodes[k].label}: " + "; ".join(f"{p}: {bp.get(p)} -> {mp.get(p)}" for p in diffs))

    w("\n## Update summary (base -> new)")
    for graph in sorted({n.graph for n in new.nodes.values()} | {n.graph for n in base.nodes.values()}):
        plus = sum(1 for k in set(new.nodes) - set(base.nodes) if new.nodes[k].graph == graph)
        minus = sum(1 for k in set(base.nodes) - set(new.nodes) if base.nodes[k].graph == graph)
        if plus or minus:
            w(f"  {graph}: +{plus} -{minus} nodes")
    changed = sorted(
        k for k in set(base.nodes) & set(new.nodes)
        if base.nodes[k].label != new.nodes[k].label or base.nodes[k].pin_defaults() != new.nodes[k].pin_defaults()
    )
    out += [
        f"  ~ [{new.nodes[k].path}] {new.nodes[k].label}: {base.nodes[k].pin_defaults()} -> {new.nodes[k].pin_defaults()}"
        for k in changed
    ]
    w(f"  wires: +{len(new.edges - base.edges)} -{len(base.edges - new.edges)}")
    return out


def splice(base: BP, mod: BP, new: BP) -> list[str]:
    added = set(mod.nodes) - set(base.nodes)
    new_graphs = {g for _, g in mod.graphs() - base.graphs()}

    def end(e: _lib.blueprint.End) -> str:
        n = mod.nodes[e.node]
        tag = "MOD " if e.node in added else "BASE" + ("" if e.node in new.nodes else "(gone after update)")
        where = "" if e.node in added else f" @{new.nodes[e.node].pos if e.node in new.nodes else n.pos}"
        return f"{tag} {n.short} '{n.label}'.{e.pin}{where}"

    out = ["## Splice points outside mod-added functions (positions of base nodes are in the updated asset)"]
    out += [
        f"  {mod.nodes[a.node].graph.split('.')[-1]}: {end(a)}  ->  {end(b)}"
        for a, b in sorted(mod.edges - base.edges, key=lambda e: (mod.nodes[e[0].node].graph, e))
        if mod.nodes[a.node].graph not in new_graphs and not (a.node in added and b.node in added)
    ]
    out.append("\n## Base wires the mod removed")
    out += [
        f"  {base.nodes[a.node].short} '{base.nodes[a.node].label}'.{a.pin}  -x-  "
        f"{base.nodes[b.node].short} '{base.nodes[b.node].label}'.{b.pin}   "
        f"{'still present after update' if (a, b) in new.edges else 'NOT present after update'}"
        for a, b in sorted(base.edges - mod.edges)
    ]
    out.append("\n## Mod-added function signatures")
    out += [
        f"  {n.graph.split('.')[-1]} {n.cls.replace('K2Node_', '')}: {[(p.name, str(p.type)) for p in n.pins if p.type.category != 'exec']}"
        for n in sorted(mod.nodes.values(), key=lambda n: (n.graph, n.cls))
        if n.graph in new_graphs and n.cls in ("K2Node_FunctionEntry", "K2Node_FunctionResult")
    ]
    return out


def validate(paths: list[pathlib.Path]) -> list[str]:
    out = []
    for path in paths:
        a = _lib.asset.Asset(path)
        nodes = [
            (p, a.cls(e), e["Extras"])
            for p, e in a.by_path.items()
            if a.cls(e).startswith(("K2Node", "EdGraphNode")) and e.get("Extras")
        ]
        errors: collections.Counter[str] = collections.Counter()
        trailers: collections.Counter[str] = collections.Counter()
        for p, cls, extras in nodes:
            try:
                _, trailing = _lib.edgraph.parse_pins(extras, a.names, a.ref)
                if trailing:
                    trailers[cls] += 1
            except _lib.edgraph.ParseError as x:
                errors[f"{x} ({p})"] += 1
        out.append(f"{path.name}: {len(nodes)} nodes, {sum(errors.values())} failed; subclass trailers: {dict(trailers)}")
        out += [f"    {e}" for e in errors]
    return out


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    for name in ("report", "splice"):
        p = sub.add_parser(name)
        p.add_argument("base", type=pathlib.Path)
        p.add_argument("mod", type=pathlib.Path)
        p.add_argument("new", type=pathlib.Path)
    sub.add_parser("validate").add_argument("dumps", type=pathlib.Path, nargs="+")
    args = parser.parse_args()
    match args.command:
        case "report":
            lines = report(BP(args.base), BP(args.mod), BP(args.new))
        case "splice":
            lines = splice(BP(args.base), BP(args.mod), BP(args.new))
        case "validate":
            lines = validate(args.dumps)
    print("\n".join(lines))
    return 0


if __name__ == "__main__":
    sys.exit(main())
