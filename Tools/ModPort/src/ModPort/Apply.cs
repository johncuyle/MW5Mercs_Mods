using ModPort.EdGraph;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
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
        var sequences = Sequences.Of(baseline, donor, target);
        var sequenceKeys = sequences.Select(p => p.Key).ToHashSet();
        bool SequenceOutput(string node, string pin, bool output) =>
            output && sequenceKeys.Contains(node) && pin.StartsWith("then_");
        pinChanges = [
            .. diff.Changed
                .Where(c => c.Member.StartsWith("pin:"))
                .Where(c => !SequenceOutput(c.Key, c.Member["pin:".Length..c.Member.LastIndexOf('.')].TrimEnd('>'), c.Member.Contains(">.")))
                .GroupBy(c => c.Key),
        ];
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

        RebuildWires(diff, t.Moved.Values.ToHashSet(), target, targetKeys, renames, sequences, conflicts);
        t.SyncImportBits();
        return new Result(
            conflicts,
            [
                .. sequences.Where(p => !p.Target.SequenceEqual(p.Base)).Select(p =>
                    $"sequence {p.Key}: the new base changed its outputs too; merged order: {string.Join(", ", p.Merged)}"),
                .. t.Problems,
                .. t.Restored.Zip(t.RestoredFrom, (k, from) => $"restored {k}: deleted from the new base, used by the mod ({from})"),
                .. t.Renamed.Where(r => !r.StartsWith("node:")).Select(r => $"renamed {r}: the new base has an object of that name"),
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
            tp.Value = [.. merged.Select((k, i) => new ObjectPropertyData(FName.DefineDummy(target.Asset, i.ToString(), int.MinValue)) { Value = new FPackageIndex(keys[k]) })];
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
                values.Add(new ObjectPropertyData(FName.DefineDummy(target.Asset, values.Count.ToString(), int.MinValue)) { Value = new FPackageIndex(index) });
            }
            da.Value = []; // translate the header only: old elements may name objects the new base deleted
            t.Translate(da);
            da.Value = [.. values];
            Replace(te, tp, da);
            return;
        }
        if (dp is ArrayPropertyData { Value: var sv } ds && sv.Length > 0 && sv.All(x => x is StructPropertyData sp && ElementKey(sp) is not null)
            && bp is ArrayPropertyData bs && tp is ArrayPropertyData ts)
        {
            MergeKeyed(key, name, bs, ds, ts, baseline, donor, target, t, conflicts);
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

    /// <summary>A struct array element's identity: its first Guid member (a variable's VarGuid).</summary>
    private static Guid? ElementKey(StructPropertyData s) =>
        s.Value.OfType<StructPropertyData>().FirstOrDefault(p => p.StructType?.ToString() == "Guid")?.Value.OfType<GuidPropertyData>().FirstOrDefault()?.Value;

    /// <summary>
    /// Three-way merge of a struct array keyed by <see cref="ElementKey"/> (<c>NewVariables</c>): the new base's
    /// elements, minus what the mod removed, with what the mod changed or added. An element both changed is a conflict
    /// and keeps the new base's value.
    /// </summary>
    private static void MergeKeyed(
        string key,
        string name,
        ArrayPropertyData b,
        ArrayPropertyData d,
        ArrayPropertyData tArray,
        Model baseline,
        Model donor,
        Model target,
        Transplant t,
        List<string> conflicts)
    {
        static Dictionary<Guid, (StructPropertyData El, string Dump)> Map(Model m, ArrayPropertyData a) =>
            a.Value.Cast<StructPropertyData>().ToDictionary(e => ElementKey(e)!.Value, e => (e, Diff.Strip(Dump.Of(m, e))));
        var bm = Map(baseline, b);
        var dm = Map(donor, d);
        var tm = Map(target, tArray);
        string Label(Guid g, StructPropertyData e) => $"{key}.{name}[{e.Value.FirstOrDefault()?.ToString() ?? g.ToString()}]";
        var result = new List<(Guid Key, PropertyData El)>();
        foreach (var (g, (te, tdump)) in tm.Select(kv => (kv.Key, kv.Value)))
        {
            var inBase = bm.TryGetValue(g, out var be);
            var inMod = dm.TryGetValue(g, out var de);
            if (inBase && !inMod)
            {
                if (tdump != be.Dump)
                {
                    conflicts.Add($"{Label(g, te)}: removed by the mod, changed by the new base; kept");
                    result.Add((g, te));
                }
                continue;
            }
            if (inBase && inMod && de.Dump != be.Dump && tdump != de.Dump)
            {
                if (tdump != be.Dump)
                {
                    conflicts.Add($"{Label(g, te)}: changed by both the mod and the new base; kept the new base's value");
                    result.Add((g, te));
                    continue;
                }
                t.Translate(de.El);
                result.Add((g, de.El));
                continue;
            }
            if (!inBase && inMod && tdump != de.Dump)
            {
                conflicts.Add($"{Label(g, te)}: added by both the mod and the new base, differently; kept the new base's");
            }
            result.Add((g, te));
        }
        var order = d.Value.Cast<StructPropertyData>().Select(e => ElementKey(e)!.Value).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            var g = order[i];
            if (bm.ContainsKey(g) || tm.ContainsKey(g))
            {
                continue;
            }
            var el = dm[g].El;
            t.Translate(el);
            var after = order.Take(i).LastOrDefault(x => result.Any(r => r.Key == x));
            result.Insert(after == default ? result.Count : result.FindIndex(r => r.Key == after) + 1, (g, el));
        }
        tArray.Value = [.. result.Select(r => r.El)];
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
        var tfields = Diff.PinFields(target, te);
        bool Conflicting(string name)
        {
            var clash = changes.Where(c => c.Member.StartsWith($"pin:{name}.")).FirstOrDefault(c =>
                tfields.GetValueOrDefault(c.Member["pin:".Length..], "") is var now && now != c.Base && now != c.Mod);
            if (clash is not null)
            {
                conflicts.Add($"{key}: pin {name} changed by both the mod and the new base; kept the new base's");
            }
            return clash is not null;
        }
        var user = tpins.User?.ToList();
        foreach (var userName in members.Where(m => m.StartsWith(Diff.UserPrefix)).Select(m => m[Diff.UserPrefix.Length..m.LastIndexOf('.')]).Distinct())
        {
            if (user is null || dpins.User is null)
            {
                conflicts.Add($"{key}: user pin {userName} changed, but the node has no user pins in the new base");
                continue;
            }
            if (Conflicting(Diff.UserPrefix + userName))
            {
                continue;
            }
            var du = dpins.User.FirstOrDefault(u => u.Name.Value == userName);
            var at = user.FindIndex(u => u.Name.Value == userName);
            if (du is null)
            {
                if (at >= 0)
                {
                    user.RemoveAt(at);
                }
                continue;
            }
            t.Translate(du);
            if (at >= 0)
            {
                user[at] = du;
            }
            else
            {
                var before = dpins.User.TakeWhile(u => u != du).Select(u => u.Name.Value).LastOrDefault(n => user.Any(u => u.Name.Value == n));
                user.Insert(before is null ? user.Count : user.FindIndex(u => u.Name.Value == before) + 1, du);
            }
        }
        foreach (var pinName in members.Where(m => !m.StartsWith(Diff.UserPrefix)).Select(m => m[..m.LastIndexOf('.')]).Distinct())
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
            if (at >= 0 && Conflicting(pinName))
            {
                continue;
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
        te.Extras = PinCodec.Write(tpins with { Pins = list, User = user }, target.Asset, target.Versions);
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
        List<Sequences.Plan> sequences,
        List<string> conflicts)
    {
        var sequenceKeys = sequences.Select(p => p.Key).ToHashSet();
        bool SequenceWire(Diff.Wire w) =>
            new[] { w.A, w.B }.Any(k => k.Output && sequenceKeys.Contains(k.Node) && k.Pin.StartsWith("then_"));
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
        foreach (var w in diff.WiresRemoved.Where(w => !SequenceWire(w)))
        {
            if (Resolve(w.A) is { } a && Resolve(w.B) is { } b)
            {
                Edit(a.Node, a.Pin.Id, l => [.. l.Where(r => !(r?.Owner.Index == b.Node && r.Id == b.Pin.Id))]);
                Edit(b.Node, b.Pin.Id, l => [.. l.Where(r => !(r?.Owner.Index == a.Node && r.Id == a.Pin.Id))]);
            }
        }
        foreach (var w in diff.WiresAdded.Where(w => !SequenceWire(w)))
        {
            if (Resolve(w.A) is not { } a || Resolve(w.B) is not { } b)
            {
                conflicts.Add($"wire {w}: an end doesn't resolve in the new base");
                continue;
            }
            Edit(a.Node, a.Pin.Id, l => l.Any(r => r?.Owner.Index == b.Node && r.Id == b.Pin.Id) ? l : [.. l, new PinRef(new FPackageIndex(b.Node), b.Pin.Id)]);
            Edit(b.Node, b.Pin.Id, l => l.Any(r => r?.Owner.Index == a.Node && r.Id == a.Pin.Id) ? l : [.. l, new PinRef(new FPackageIndex(a.Node), a.Pin.Id)]);
        }
        (int Node, Pin Pin)? Input(string endpoint)
        {
            var cut = endpoint.LastIndexOf(':');
            if (endpoint.StartsWith("(unlinked") || cut < 0 || !keys.TryGetValue(endpoint[..cut], out var index))
            {
                return null;
            }
            var pin = Pins(index).Pins?.OfType<Pin>().FirstOrDefault(p => p.Name.Value == endpoint[(cut + 1)..] && !p.IsOutput);
            return pin is null ? null : (index, pin);
        }
        foreach (var plan in sequences)
        {
            var s = keys[plan.Key];
            var list = Pins(s).Pins!.ToList();
            var outputs = list.OfType<Pin>().Where(Sequences.IsOutput).OrderBy(Sequences.Number).ToList();
            var byTarget = outputs.Zip(plan.Target).GroupBy(x => x.Second).ToDictionary(g => g.Key, g => g.First().First);
            var insertAt = list.FindIndex(p => p is not null && Sequences.IsOutput(p));
            list.RemoveAll(p => p is not null && Sequences.IsOutput(p));
            var template = outputs[0];
            var rebuilt = new List<Pin?>();
            foreach (var (endpoint, i) in plan.Merged.Select((e, i) => (e, i)))
            {
                var name = new Label(template.Name.Name is null ? null : new FName(target.Asset, $"then_{i}"), template.Name.Legacy is null ? null : new FString($"then_{i}"));
                if (byTarget.TryGetValue(endpoint, out var kept))
                {
                    rebuilt.Add(kept with { Name = name });
                    continue;
                }
                var id = Guid.NewGuid();
                var added = template with
                {
                    Id = id,
                    RefId = id,
                    Name = name,
                    Links = [],
                    PersistentGuid = template.PersistentGuid == Guid.Empty ? Guid.Empty : Guid.NewGuid(),
                };
                if (!endpoint.StartsWith("(unlinked"))
                {
                    if (Input(endpoint) is { } to)
                    {
                        added = added with { Links = [new PinRef(new FPackageIndex(to.Node), to.Pin.Id)] };
                        Edit(to.Node, to.Pin.Id, l => [.. l, new PinRef(new FPackageIndex(s), id)]);
                    }
                    else
                    {
                        conflicts.Add($"sequence {plan.Key}: output target {endpoint} doesn't resolve in the new base");
                    }
                }
                rebuilt.Add(added);
            }
            foreach (var (pin, endpoint) in outputs.Zip(plan.Target).Where(x => !plan.Merged.Contains(x.Second)))
            {
                if (Input(endpoint) is { } to)
                {
                    Edit(to.Node, to.Pin.Id, l => [.. l.Where(r => !(r?.Owner.Index == s && r.Id == pin.Id))]);
                }
            }
            list.InsertRange(insertAt < 0 ? list.Count : insertAt, rebuilt);
            cache[s] = Pins(s) with { Pins = list };
        }
        foreach (var (index, np) in cache)
        {
            ((NormalExport)target.Asset.Exports[index - 1]).Extras = PinCodec.Write(np, target.Asset, target.Versions);
        }
    }
}
