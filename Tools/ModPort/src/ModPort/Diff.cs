using ModPort.EdGraph;
using UAssetAPI.ExportTypes;

namespace ModPort;

/// <summary>What a mod changed relative to its base, in index-independent terms.</summary>
public sealed record Diff(
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    IReadOnlyList<Diff.Change> Changed,
    IReadOnlyList<Diff.Wire> WiresAdded,
    IReadOnlyList<Diff.Wire> WiresRemoved)
{
    /// <summary>A pin as (node key, pin name, direction).</summary>
    public sealed record PinKey(string Node, string Pin, bool Output)
    {
        public override string ToString() => $"{Node}:{Pin}{(Output ? ">" : "<")}";
    }

    /// <summary>An undirected link between two pins, stored in a canonical order.</summary>
    public sealed record Wire(PinKey A, PinKey B)
    {
        public static Wire Of(PinKey x, PinKey y) => string.CompareOrdinal(x.ToString(), y.ToString()) <= 0 ? new(x, y) : new(y, x);

        public override string ToString() => $"{A} -- {B}";
    }

    /// <summary>One changed property (<c>prop:Name</c>) or pin field (<c>pin:Name&gt;.Default</c>) of a common object.</summary>
    public sealed record Change(string Key, string Member, string Base, string Mod);

    /// <summary>Properties that churn on every save without meaning anything.</summary>
    private static readonly HashSet<string> Noise =
    [
        "GraphGuid",
        "MemberGuid",
        "ErrorType",
        "ErrorMsg",
        "bHasCompilerMessage",
        "LastEditedDocuments",
        "Breakpoints",
        "BlueprintGuid",
        "bExpandedInDesigner",
    ];

    public static Diff Of(Model b, Model m)
    {
        var added = m.Objects.Keys.Except(b.Objects.Keys).Order(StringComparer.Ordinal).ToList();
        var removed = b.Objects.Keys.Except(m.Objects.Keys).Order(StringComparer.Ordinal).ToList();
        var changed = b.Objects.Keys.Intersect(m.Objects.Keys)
            .Order(StringComparer.Ordinal)
            .SelectMany(k => Changes(k, b, b.Objects[k], m, m.Objects[k]))
            .ToList();
        var bw = Wires(b);
        var mw = Wires(m);
        return new Diff(added, removed, changed, [.. mw.Except(bw).OrderBy(w => w.ToString())], [.. bw.Except(mw).OrderBy(w => w.ToString())]);
    }

    private static IEnumerable<Change> Changes(string key, Model b, NormalExport be, Model m, NormalExport me)
    {
        var bp = Properties(b, be);
        var mp = Properties(m, me);
        foreach (var name in bp.Keys.Union(mp.Keys).Where(n => !Noise.Contains(n)).Order(StringComparer.Ordinal))
        {
            var x = bp.GetValueOrDefault(name, "");
            var y = mp.GetValueOrDefault(name, "");
            if (x != y)
            {
                yield return new Change(key, "prop:" + name, x, y);
            }
        }
        var bpins = PinFields(b, be);
        var mpins = PinFields(m, me);
        foreach (var name in bpins.Keys.Union(mpins.Keys).Order(StringComparer.Ordinal))
        {
            var x = bpins.GetValueOrDefault(name, "");
            var y = mpins.GetValueOrDefault(name, "");
            if (x != y)
            {
                yield return new Change(key, "pin:" + name, x, y);
            }
        }
    }

    private static Dictionary<string, string> Properties(Model model, NormalExport e) =>
        e.Data.GroupBy(p => p.ArrayIndex == 0 ? p.Name.ToString() : $"{p.Name}[{p.ArrayIndex}]")
            .ToDictionary(g => g.Key, g => Strip(Dump.Of(model, g.First())));

    /// <summary>Drop nested properties named in <see cref="Noise"/> (e.g. MemberGuid inside a MemberReference).</summary>
    public static string Strip(string json)
    {
        var token = Newtonsoft.Json.Linq.JToken.Parse(json);
        foreach (var o in (token is Newtonsoft.Json.Linq.JContainer c ? c.DescendantsAndSelf() : [token]).OfType<Newtonsoft.Json.Linq.JObject>().ToList())
        {
            if (o.Parent is Newtonsoft.Json.Linq.JArray && o["Name"]?.ToString() is { } n && Noise.Contains(n))
            {
                o.Remove();
            }
        }
        return token.ToString(Newtonsoft.Json.Formatting.None);
    }

    /// <summary>
    /// Per pin: its type and defaults; per user pin (<see cref="UserPin"/>, keyed <c>[user]name</c>): its type,
    /// direction and default. Links are compared separately as wires.
    /// </summary>
    public static Dictionary<string, string> PinFields(Model model, NormalExport e)
    {
        if (!Nodes.IsNode(e) || e.Extras is not { Length: > 0 } || PinCodec.Read(e.Extras, model.Asset, model.Versions) is not { Pins: { } pins } node)
        {
            return [];
        }
        string Type(PinType t) => Dump.Of(model, t with { IsUObjectWrapper = false, Member = t.Member with { Guid = Guid.Empty } });
        var fields = new Dictionary<string, string>();
        foreach (var p in pins.OfType<Pin>())
        {
            var name = $"{p.Name}{(p.IsOutput ? ">" : "<")}";
            fields[name + ".Type"] = Type(p.Type);
            fields[name + ".Default"] = $"{p.Default} | {p.AutogeneratedDefault} | {model.Ref(p.DefaultObject)} | {p.DefaultText}";
            fields[name + ".Bits"] = p.Bits.ToString();
        }
        foreach (var u in node.User ?? [])
        {
            fields[$"{UserPrefix}{u.Name}.Value"] = $"{Type(u.Type)} | {u.Direction} | {u.Default}";
        }
        return fields;
    }

    public const string UserPrefix = "[user]";

    private static HashSet<Wire> Wires(Model model)
    {
        var pins = new Dictionary<(int Owner, Guid Id), PinKey>();
        var links = new List<(PinKey From, (int Owner, Guid Id) To)>();
        foreach (var (index, key) in model.Keys)
        {
            var e = (NormalExport)model.Asset.Exports[index - 1];
            if (!Nodes.IsNode(e) || e.Extras is not { Length: > 0 } || PinCodec.Read(e.Extras, model.Asset, model.Versions).Pins is not { } list)
            {
                continue;
            }
            foreach (var p in list.OfType<Pin>())
            {
                var pk = new PinKey(key, p.Name.Value, p.IsOutput);
                pins[(index, p.Id)] = pk;
                links.AddRange(p.Links.OfType<PinRef>().Select(l => (pk, (l.Owner.Index, l.Id))));
            }
        }
        return [.. links.Select(l => Wire.Of(l.From, pins.TryGetValue(l.To, out var to) ? to : new PinKey($"?{l.To.Owner}", l.To.Id.ToString(), false)))];
    }
}
