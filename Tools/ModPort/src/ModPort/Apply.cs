using ModPort.EdGraph;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>
/// Applies a mod's <see cref="Diff"/> to a new base. The mod asset (the donor) supplies the values; the diff says
/// what to take. Steps: move added objects (append-only), merge changed properties (ordered reference arrays
/// element-wise, everything else whole-value with an upstream-change check), apply pin changes, then rebuild the
/// mod's wires.
/// </summary>
public sealed class Apply
{
    public sealed record Result(IReadOnlyList<string> Conflicts, IReadOnlyList<string> Problems);

    public static Result Run(Diff diff, Model baseline, Model donor, Model target)
    {
        var conflicts = new List<string>();
        var t = new Transplant(donor, target);
        t.Reserve(OuterFirst(diff.Added, donor));
        var reserved = t.Moved.ToDictionary(kv => kv.Key, kv => kv.Value);
        var keyOfDonor = donor.Keys;

        // Keys of moved objects, so later steps can find them in the target.
        var targetKeys = target.Keys.ToDictionary(kv => kv.Value, kv => kv.Key);
        foreach (var (from, to) in reserved)
        {
            targetKeys[keyOfDonor[from]] = to;
        }

        // Property changes on common objects (captured from the donor before the move mutates shared state).
        var propertyChanges = diff.Changed.Where(c => c.Member.StartsWith("prop:")).GroupBy(c => c.Key).ToList();
        var pinChanges = diff.Changed.Where(c => c.Member.StartsWith("pin:")).GroupBy(c => c.Key).ToList();

        var containers = Containers(donor);
        t.Move();

        foreach (var group in propertyChanges)
        {
            if (!target.Objects.TryGetValue(group.Key, out var te))
            {
                if (!group.All(c => c.Member.StartsWith("prop:NodePos")))
                {
                    conflicts.Add($"{group.Key}: changed by the mod but deleted from the new base");
                }
                continue; // a deleted node the mod only moved
            }
            var de = donor.Objects[group.Key];
            var be = baseline.Objects[group.Key];
            foreach (var change in group)
            {
                t.Context = $"{group.Key}.{change.Member}";
                MergeProperty(change, be, de, te, baseline, donor, target, t, targetKeys, conflicts);
            }
        }

        var renames = new Dictionary<Diff.PinKey, string>();
        foreach (var group in pinChanges)
        {
            if (!target.Objects.TryGetValue(group.Key, out var te) || te.Extras is not { Length: > 0 })
            {
                conflicts.Add($"{group.Key}: pins changed by the mod but node missing from the new base");
                continue;
            }
            t.Context = group.Key;
            ApplyPinChanges(group.Key, [.. group], donor, target, t, targetKeys[group.Key], renames, conflicts);
        }

        t.Move(); // objects the merges pulled in
        foreach (var (from, to) in t.Moved)
        {
            targetKeys[keyOfDonor[from]] = to;
        }
        Relink(t.Restored, containers, target, targetKeys, conflicts);

        RebuildWires(diff, t.Moved.Values.ToHashSet(), target, targetKeys, renames, conflicts);
        return new Result(
            conflicts,
            [
                .. t.Problems,
                .. t.Restored.Zip(t.RestoredFrom, (k, from) => $"restored {k}: deleted from the new base, used by the mod ({from})"),
                .. renames.Select(r => $"renamed pin {r.Key.Node}:{r.Key.Pin} to {r.Value}: the new base added a pin of that name"),
            ]);
    }

    /// <summary>
    /// Restored objects were removed from their parents' containers upstream (a panel's Slots, the tree's AllWidgets).
    /// Put each back wherever the donor has it, in the donor's order.
    /// </summary>
    private static void Relink(IReadOnlyList<string> restored, IReadOnlyList<Container> containers, Model target, Dictionary<string, int> keys, List<string> conflicts)
    {
        var set = restored.ToHashSet();
        var keyOf = keys.ToDictionary(kv => kv.Value, kv => kv.Key);
        string TargetRef(FPackageIndex i) => keyOf.TryGetValue(i.Index, out var k) ? k : target.Ref(i);
        foreach (var (key, name, dkeys) in containers)
        {
            if (set.Contains(key) || !dkeys.Any(set.Contains) || !target.Objects.TryGetValue(key, out var te))
            {
                continue;
            }
            var tp = te.Data.OfType<ArrayPropertyData>().FirstOrDefault(p => p.Name.ToString() == name);
            if (tp is null)
            {
                conflicts.Add($"{key}.{name}: holds a restored object, missing from the new base");
                continue;
            }
            var tkeys = tp.Value.Cast<ObjectPropertyData>().Select(x => TargetRef(x.Value)).ToList();
            var merged = MergeRefs([.. dkeys.Where(k => !set.Contains(k))], dkeys, tkeys);
            tp.Value = [.. merged.Select((k, i) => new ObjectPropertyData(new FName(target.Asset, i.ToString())) { Value = new FPackageIndex(keys[k]) })];
        }
    }

    private sealed record Container(string Key, string Name, List<string> Items);

    /// <summary>The donor's reference arrays, as keys: read before the transplant rewrites donor indices.</summary>
    private static List<Container> Containers(Model donor) =>
    [
        .. donor.Objects.SelectMany(o => o.Value.Data.OfType<ArrayPropertyData>()
            .Where(p => p.Value.FirstOrDefault() is ObjectPropertyData)
            .Select(p => new Container(o.Key, p.Name.ToString(), [.. p.Value.Cast<ObjectPropertyData>().Select(x => donor.Ref(x.Value))]))),
    ];

    /// <summary>Order added keys so every object comes after its outer.</summary>
    private static List<string> OuterFirst(IReadOnlyList<string> added, Model donor)
    {
        var set = added.ToHashSet();
        var depth = new Dictionary<string, int>();
        int Depth(string key)
        {
            if (depth.TryGetValue(key, out var d))
            {
                return d;
            }
            var e = donor.Objects[key];
            var outer = e.OuterIndex.Index > 0 && donor.Keys.TryGetValue(e.OuterIndex.Index, out var ok) && set.Contains(ok) ? Depth(ok) + 1 : 0;
            return depth[key] = outer;
        }
        return [.. added.OrderBy(Depth).ThenBy(k => k, StringComparer.Ordinal)];
    }

    private static void MergeProperty(
        Diff.Change change,
        NormalExport be,
        NormalExport de,
        NormalExport te,
        Model baseline,
        Model donor,
        Model target,
        Transplant t,
        Dictionary<string, int> targetKeys,
        List<string> conflicts)
    {
        var key = change.Key;
        var name = change.Member["prop:".Length..];
        PropertyData? Find(NormalExport e) => e.Data.FirstOrDefault(p => p.Name.ToString() == name);
        var bp = Find(be);
        var dp = Find(de);
        var tp = Find(te);
        if (dp is ArrayPropertyData { Value: var dv } da && dv.All(x => x is ObjectPropertyData)
            && (bp is ArrayPropertyData or null) && (tp is ArrayPropertyData or null))
        {
            var merged = MergeRefs(
                bp is ArrayPropertyData ba ? ba.Value.Select(x => baseline.Ref(((ObjectPropertyData)x).Value)).ToList() : [],
                dv.Select(x => donor.Ref(((ObjectPropertyData)x).Value)).ToList(),
                tp is ArrayPropertyData ta ? ta.Value.Select(x => target.Ref(((ObjectPropertyData)x).Value)).ToList() : []);
            var values = new List<PropertyData>();
            foreach (var r in merged)
            {
                if (!targetKeys.TryGetValue(r, out var index))
                {
                    conflicts.Add($"{key}.{name}: element {r} doesn't resolve in the new base");
                    continue;
                }
                values.Add(new ObjectPropertyData(new FName(target.Asset, values.Count.ToString())) { Value = new FPackageIndex(index) });
            }
            da.Value = []; // translate the header only: old elements may name objects the new base deleted
            t.Translate(da);
            da.Value = [.. values];
            Replace(te, tp, da);
            return;
        }
        var baseDump = bp is null ? "" : Diff.Strip(Dump.Of(baseline, bp));
        var targetDump = tp is null ? "" : Diff.Strip(Dump.Of(target, tp));
        if (targetDump == change.Mod)
        {
            return; // the new base made the same change
        }
        if (baseDump != targetDump && !name.StartsWith("NodePos"))
        {
            conflicts.Add($"{key}.{name}: changed by both the mod and the new base; kept the new base's value");
            return;
        }
        if (baseDump != targetDump)
        {
            return; // the new base moved the node too: keep its layout
        }
        if (dp is null)
        {
            te.Data.Remove(tp!);
            return;
        }
        t.Translate(dp);
        Replace(te, tp, dp);
    }

    private static void Replace(NormalExport e, PropertyData? old, PropertyData value)
    {
        var at = old is null ? -1 : e.Data.IndexOf(old);
        if (at >= 0)
        {
            e.Data[at] = value;
        }
        else
        {
            e.Data.Add(value);
        }
    }

    /// <summary>Three-way merge of ordered key lists: the target, minus what the mod removed, plus what it added.</summary>
    public static List<string> MergeRefs(List<string> b, List<string> m, List<string> t)
    {
        var removed = b.Except(m).ToHashSet();
        var result = t.Where(x => !removed.Contains(x)).ToList();
        for (var i = 0; i < m.Count; i++)
        {
            if (b.Contains(m[i]) || result.Contains(m[i]))
            {
                continue;
            }
            var after = m.Take(i).LastOrDefault(result.Contains);
            result.Insert(after is null ? 0 : result.IndexOf(after) + 1, m[i]);
        }
        return result;
    }

    private static void ApplyPinChanges(
        string key,
        List<Diff.Change> changes,
        Model donor,
        Model target,
        Transplant t,
        int targetIndex,
        Dictionary<Diff.PinKey, string> renames,
        List<string> conflicts)
    {
        var members = changes.Select(c => c.Member["pin:".Length..]).ToList();
        var te = (NormalExport)target.Asset.Exports[targetIndex - 1];
        var de = donor.Objects[key];
        var tpins = PinCodec.Read(te.Extras, target.Asset, target.Versions);
        var dpins = PinCodec.Read(de.Extras, donor.Asset, donor.Versions);
        if (tpins.Pins is null || dpins.Pins is null)
        {
            conflicts.Add($"{key}: legacy pin layout");
            return;
        }
        var list = tpins.Pins.ToList();
        foreach (var pinName in members.Select(m => m[..m.LastIndexOf('.')]).Distinct())
        {
            static string PinKey(Pin p) => $"{p.Name}{(p.IsOutput ? ">" : "<")}";
            var dp = dpins.Pins.OfType<Pin>().FirstOrDefault(p => PinKey(p) == pinName);
            var at = list.FindIndex(p => p is not null && PinKey(p) == pinName);
            if (dp is null)
            {
                if (at >= 0)
                {
                    list.RemoveAt(at);
                }
                continue;
            }
            // Keep the target's pin id (other nodes link to it), take the mod's type and defaults.
            var moved = dp with { Links = [], };
            t.Translate(moved);
            moved = moved with { Owner = new FPackageIndex(targetIndex), RefOwner = new FPackageIndex(targetIndex) };
            var added = changes.Where(c => c.Member.StartsWith($"pin:{pinName}.")).All(c => c.Base == "");
            if (at >= 0 && added)
            {
                // The mod added this pin and the new base added one of the same name (a sequence's then_N): keep
                // both, under a free name, and point the mod's wires at it.
                var taken = list.OfType<Pin>().Concat(dpins.Pins.OfType<Pin>()).Select(p => p.Name.Value).ToHashSet();
                var m = System.Text.RegularExpressions.Regex.Match(dp.Name.Value, @"^(.*_)(\d+)$");
                if (!m.Success)
                {
                    conflicts.Add($"{key}: pin {pinName} added by both the mod and the new base");
                    continue;
                }
                var n = int.Parse(m.Groups[2].Value);
                string free;
                do
                {
                    free = $"{m.Groups[1].Value}{++n}";
                }
                while (taken.Contains(free));
                renames[new Diff.PinKey(key, dp.Name.Value, dp.IsOutput)] = free;
                moved = moved with { Name = new Label(moved.Name.Name is null ? null : new FName(target.Asset, free), moved.Name.Legacy is null ? null : new FString(free)) };
                at = -1;
            }
            if (at >= 0)
            {
                var old = list[at]!;
                list[at] = moved with { Id = old.Id, RefId = old.RefId, PersistentGuid = old.PersistentGuid, Links = old.Links };
            }
            else
            {
                var before = dpins.Pins.TakeWhile(p => p != dp).OfType<Pin>().Select(PinKey).LastOrDefault(k => list.Any(p => p is not null && PinKey(p) == k));
                list.Insert(before is null ? list.Count : list.FindIndex(p => p is not null && PinKey(p) == before) + 1, moved);
            }
        }
        te.Extras = PinCodec.Write(tpins with { Pins = list }, target.Asset, target.Versions);
    }

    /// <summary>
    /// Wires are rebuilt from the diff: links on moved nodes are cleared (their pin ids for base nodes are the donor's),
    /// then every added wire is linked on both ends and every removed wire unlinked.
    /// </summary>
    private static void RebuildWires(
        Diff diff,
        HashSet<int> moved,
        Model target,
        Dictionary<string, int> keys,
        Dictionary<Diff.PinKey, string> renames,
        List<string> conflicts)
    {
        var cache = new Dictionary<int, NodePins>();
        NodePins Pins(int index) => cache.TryGetValue(index, out var p) ? p
            : cache[index] = PinCodec.Read(((NormalExport)target.Asset.Exports[index - 1]).Extras, target.Asset, target.Versions);
        foreach (var index in moved.Where(i => Nodes.IsNode(target.Asset.Exports[i - 1])))
        {
            var np = Pins(index);
            cache[index] = np with { Pins = np.Pins?.Select(p => p is null ? null : p with { Links = [] }).ToList() };
        }
        (int Node, Pin Pin)? Resolve(Diff.PinKey k)
        {
            if (!keys.TryGetValue(k.Node, out var index))
            {
                return null;
            }
            var name = renames.GetValueOrDefault(k, k.Pin);
            var pin = Pins(index).Pins?.OfType<Pin>().FirstOrDefault(p => p.Name.Value == name && p.IsOutput == k.Output);
            return pin is null ? null : (index, pin);
        }
        void Edit(int node, Guid pinId, Func<IReadOnlyList<PinRef?>, IReadOnlyList<PinRef?>> f)
        {
            var np = Pins(node);
            cache[node] = np with { Pins = np.Pins!.Select(p => p is not null && p.Id == pinId ? p with { Links = f(p.Links) } : p).ToList() };
        }
        foreach (var w in diff.WiresRemoved)
        {
            if (Resolve(w.A) is { } a && Resolve(w.B) is { } b)
            {
                Edit(a.Node, a.Pin.Id, l => [.. l.Where(r => !(r?.Owner.Index == b.Node && r.Id == b.Pin.Id))]);
                Edit(b.Node, b.Pin.Id, l => [.. l.Where(r => !(r?.Owner.Index == a.Node && r.Id == a.Pin.Id))]);
            }
        }
        foreach (var w in diff.WiresAdded)
        {
            if (Resolve(w.A) is not { } a || Resolve(w.B) is not { } b)
            {
                conflicts.Add($"wire {w}: an end doesn't resolve in the new base");
                continue;
            }
            Edit(a.Node, a.Pin.Id, l => l.Any(r => r?.Owner.Index == b.Node && r.Id == b.Pin.Id) ? l : [.. l, new PinRef(new FPackageIndex(b.Node), b.Pin.Id)]);
            Edit(b.Node, b.Pin.Id, l => l.Any(r => r?.Owner.Index == a.Node && r.Id == a.Pin.Id) ? l : [.. l, new PinRef(new FPackageIndex(a.Node), a.Pin.Id)]);
        }
        foreach (var (index, np) in cache)
        {
            ((NormalExport)target.Asset.Exports[index - 1]).Extras = PinCodec.Write(np, target.Asset, target.Versions);
        }
    }
}
