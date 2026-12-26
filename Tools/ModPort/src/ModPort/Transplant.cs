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
            Uniquify(e);
            if (target.Asset.Exports.Count != to - 1)
            {
                throw new InvalidOperationException($"export slot {to} out of order");
            }
            target.Asset.Exports.Add(e);
        }
    }

    /// <summary>Moved objects renamed because the new base already has an object of that name in the same outer.</summary>
    public List<string> Renamed { get; } = [];

    /// <summary>
    /// The engine finds an export by outer and name, so two siblings with one name leave the second unloaded (an
    /// <c>RF_NeedLoad</c> assertion when the package's linker detaches). The editor names nodes and slots from a
    /// per-class counter, so a mod's <c>K2Node_CreateWidget_3</c> can meet the new base's: give it the next free number.
    /// </summary>
    private void Uniquify(Export e)
    {
        var siblings = target.Asset.Exports.Where(x => x.OuterIndex.Index == e.OuterIndex.Index).Select(x => x.ObjectName).ToList();
        static bool Same(FName a, FName b) => a.Number == b.Number && string.Equals(a.Value.Value, b.Value.Value, StringComparison.OrdinalIgnoreCase);
        if (!siblings.Any(x => Same(x, e.ObjectName)))
        {
            return;
        }
        var stem = e.ObjectName.Value.Value;
        var number = siblings.Where(x => string.Equals(x.Value.Value, stem, StringComparison.OrdinalIgnoreCase)).Max(x => x.Number) + 1;
        var old = e.ObjectName.ToString();
        e.ObjectName = new FName(target.Asset, stem, number);
        Renamed.Add($"{Context}: {old} -> {e.ObjectName}");
    }

    /// <summary>
    /// The asset registry's dependency data holds one bit per import (used in game); the editor rejects the package's
    /// registry data when the count doesn't match the import table. New imports are marked used, the safe choice;
    /// the editor recomputes the bits when it saves.
    /// </summary>
    public void SyncImportBits()
    {
        if (target.Asset.ImportBits is { } bits && bits.Length < target.Asset.Imports.Count)
        {
            var old = bits.Length;
            bits.Length = target.Asset.Imports.Count;
            for (var i = old; i < bits.Length; i++)
            {
                bits[i] = true;
            }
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
        // The FName constructor leaves PackageName null, which serializes as name-map entry 0: an editor asset then
        // imports the object from whatever package that entry names.
        t.Imports.Add(new Import(
            Names.Rebind(d.ClassPackage, t),
            Names.Rebind(d.ClassName, t),
            new FPackageIndex(outer),
            Names.Rebind(d.ObjectName, t),
            d.bImportOptional)
        {
            PackageName = d.PackageName is null ? null : Names.Rebind(d.PackageName, t),
        });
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
