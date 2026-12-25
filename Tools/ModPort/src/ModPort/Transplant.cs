using ModPort.EdGraph;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>
/// Moves objects from a donor asset (a freshly loaded mod asset) into a target asset (the new base). References are
/// translated by meaning: modelled exports by key, other exports by outer path, imports by full path (added to the
/// target when missing). Names are re-bound to the target's name map. Donor objects are mutated in place, so the
/// donor must not be reused afterwards.
/// </summary>
public sealed class Transplant
{
    private readonly Model donor;
    private readonly Model target;
    private readonly Dictionary<int, int> exports = [];
    private readonly Dictionary<int, int> imports = [];

    /// <summary>Donor export index of each moved object, to target export index.</summary>
    public IReadOnlyDictionary<int, int> Moved => exports;

    public List<string> Problems { get; } = [];

    public Transplant(Model donor, Model target)
    {
        this.donor = donor;
        this.target = target;
    }

    /// <summary>Reserve target slots for donor objects, so references between them resolve. Call before <see cref="Move"/>.</summary>
    public void Reserve(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            Reserve(DonorIndex(key));
        }
    }

    private int Reserve(int donorIndex)
    {
        var slot = (next ??= target.Asset.Exports.Count) + 1;
        next = slot;
        exports[donorIndex] = slot;
        pending.Enqueue(donorIndex);
        return slot;
    }

    private readonly Queue<int> pending = [];
    private int? next;

    /// <summary>
    /// Donor objects the mod uses that the new base no longer has (deleted upstream). They are carried over with the
    /// mod's objects; the caller re-links them into their parents' containers and reports them.
    /// </summary>
    public List<string> Restored { get; } = [];

    /// <summary>What is being translated, for reports: the object a restored dependency was reached from.</summary>
    public string Context { get; set; } = "";

    public List<string> RestoredFrom { get; } = [];

    /// <summary>Append the reserved donor objects to the target, in reservation order, then any they pull in.</summary>
    public void Move()
    {
        while (pending.TryDequeue(out var from))
        {
            var to = exports[from];
            var e = donor.Asset.Exports[from - 1];
            Context = donor.Keys.TryGetValue(from, out var k) ? k : Refs.Path(donor.Asset, new FPackageIndex(from));
            Translate(e);
            e.Asset = target.Asset;
            if (target.Asset.Exports.Count != to - 1)
            {
                throw new InvalidOperationException($"export slot {to} out of order");
            }
            target.Asset.Exports.Add(e);
        }
    }

    /// <summary>Translate a donor object (export, property, decoded pins) into target terms, in place.</summary>
    public void Translate(object o)
    {
        if (o is NormalExport { Extras.Length: > 0 } ne && Nodes.IsNode(ne))
        {
            var pins = PinCodec.Read(ne.Extras, donor.Asset, donor.Versions);
            TranslateRawStructs(ne.Data);
            Walker().Walk(ne);
            Walker().Walk(pins);
            ne.Extras = PinCodec.Write(pins, target.Asset, target.Versions);
            return;
        }
        if (o is NormalExport n)
        {
            TranslateRawStructs(n.Data);
        }
        if (o is PropertyData p)
        {
            TranslateRawStructs([p]);
        }
        Walker().Walk(o);
    }

    public int DonorIndex(string key) =>
        donor.Keys.FirstOrDefault(kv => kv.Value == key) is { Value: not null } kv ? kv.Key : throw new KeyNotFoundException(key);

    private Walker Walker() => new(TranslateIndex, TranslateName);

    private void TranslateName(FName n)
    {
        if (n.IsDummy || ReferenceEquals(n.Asset, target.Asset))
        {
            return;
        }
        var value = n.Value;
        n.Asset = target.Asset;
        n.Value = value;
    }

    private void TranslateIndex(FPackageIndex i) => i.Index = Map(i.Index);

    private int Map(int index)
    {
        switch (index)
        {
            case 0:
                return 0;
            case > 0 when exports.TryGetValue(index, out var moved):
                return moved;
            case > 0:
                var key = donor.Ref(new FPackageIndex(index));
                var hit = target.Keys.FirstOrDefault(kv => kv.Value == key);
                if (hit.Value is not null)
                {
                    return hit.Key;
                }
                var path = Refs.Path(donor.Asset, new FPackageIndex(index));
                var byPath = target.Asset.Exports.FindIndex(e => Refs.Path(target.Asset, FPackageIndex.FromExport(target.Asset.Exports.IndexOf(e))) == path);
                if (byPath >= 0)
                {
                    return byPath + 1;
                }
                Restored.Add(key);
                RestoredFrom.Add(Context);
                return Reserve(index);
            default:
                return imports.TryGetValue(index, out var mapped) ? mapped : imports[index] = Import(index);
        }
    }

    /// <summary>Find or add the target import matching a donor import (class package, class, outer chain, name).</summary>
    private int Import(int donorIndex)
    {
        var d = new FPackageIndex(donorIndex).ToImport(donor.Asset);
        var outer = d.OuterIndex.Index == 0 ? 0 : Map(d.OuterIndex.Index);
        var t = target.Asset;
        for (var i = 0; i < t.Imports.Count; i++)
        {
            var x = t.Imports[i];
            if (Names.Same(x.ObjectName, d.ObjectName) && Names.Same(x.ClassName, d.ClassName)
                && Names.Same(x.ClassPackage, d.ClassPackage) && x.OuterIndex.Index == outer)
            {
                return -(i + 1);
            }
        }
        t.Imports.Add(new Import(
            Names.Rebind(d.ClassPackage, t),
            Names.Rebind(d.ClassName, t),
            new FPackageIndex(outer),
            Names.Rebind(d.ObjectName, t),
            d.bImportOptional));
        return -t.Imports.Count;
    }

    /// <summary>Natively serialized FEdGraphPinType structs hold names in their bytes: decode, translate, re-encode.</summary>
    private void TranslateRawStructs(IEnumerable<PropertyData> data)
    {
        foreach (var p in data)
        {
            switch (p)
            {
                case RawStructPropertyData { Value: { } raw } r when r.StructType?.ToString() == "EdGraphPinType":
                    var t = PinCodec.ReadPinType(raw, donor.Asset, donor.Versions);
                    Walker().Walk(t);
                    r.Value = PinCodec.WritePinType(t, target.Asset, target.Versions);
                    break;
                case StructPropertyData s:
                    TranslateRawStructs(s.Value ?? []);
                    break;
                case ArrayPropertyData a:
                    TranslateRawStructs(a.Value ?? []);
                    break;
                case MapPropertyData m:
                    TranslateRawStructs(m.Value.Keys.Concat(m.Value.Values));
                    break;
            }
        }
    }
}
