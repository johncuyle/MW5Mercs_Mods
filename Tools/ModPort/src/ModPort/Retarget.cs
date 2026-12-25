using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>
/// Moves a widget into another panel, for when the new base reorganized a layout the mod adds to. Example (DLC9): the
/// mechlab callouts moved from <c>HorizontalBox_1</c> to <c>StandardCallouts</c>, so a callout the mod added to
/// <c>HorizontalBox_1</c> must follow them.
/// </summary>
public static class Retarget
{
    /// <summary>
    /// Move <paramref name="widget"/>'s slot from its panel to <paramref name="panel"/>, after the slot holding
    /// <paramref name="after"/> (or last). The slot keeps its layout properties; it is renamed if its name is taken
    /// in the new panel. Both panels must use the same slot class.
    /// </summary>
    public static void Widget(Model model, string widget, string panel, string? after)
    {
        var asset = model.Asset;
        NormalExport Find(string name) =>
            model.Objects.FirstOrDefault(o => o.Key.EndsWith($".WidgetTree.{name}")).Value
            ?? throw new KeyNotFoundException($"widget {name}");
        NormalExport At(FPackageIndex i) => (NormalExport)i.ToExport(asset);
        static T Prop<T>(NormalExport e, string name) where T : PropertyData =>
            e.Data.OfType<T>().FirstOrDefault(p => p.Name.ToString() == name) ?? throw new KeyNotFoundException($"{e.ObjectName}.{name}");

        var we = Find(widget);
        var to = Find(panel);
        var slotRef = Prop<ObjectPropertyData>(we, "Slot").Value;
        var slot = At(slotRef);
        var parent = Prop<ObjectPropertyData>(slot, "Parent");
        var from = At(parent.Value);
        var fromSlots = Prop<ArrayPropertyData>(from, "Slots");
        var toSlots = Prop<ArrayPropertyData>(to, "Slots");
        var siblings = toSlots.Value.Cast<ObjectPropertyData>().Select(x => At(x.Value)).ToList();
        var slotClass = slot.GetExportClassType()?.ToString();
        if (siblings.FirstOrDefault() is { } s && s.GetExportClassType()?.ToString() != slotClass)
        {
            throw new InvalidOperationException($"{panel} holds {s.GetExportClassType()}, not {slotClass}");
        }

        var toIndex = FPackageIndex.FromExport(asset.Exports.IndexOf(to));
        fromSlots.Value = Renumber(model, fromSlots.Value.Cast<ObjectPropertyData>().Where(x => x.Value.Index != slotRef.Index));
        slot.OuterIndex = toIndex;
        parent.Value = toIndex;
        var taken = asset.Exports.Where(e => e != slot && e.OuterIndex.Index == toIndex.Index).Select(e => e.ObjectName.ToString()).ToHashSet();
        if (taken.Contains(slot.ObjectName.ToString()))
        {
            var prefix = slot.ObjectName.Value.Value;
            var n = 0;
            while (taken.Contains($"{prefix}_{n}"))
            {
                n++;
            }
            slot.ObjectName = new FName(asset, prefix, n + 1); // FName numbers are stored one above the suffix
        }

        var list = toSlots.Value.Cast<ObjectPropertyData>().ToList();
        var at = after is null ? -1 : siblings.FindIndex(x => Prop<ObjectPropertyData>(x, "Content").Value.Index == FPackageIndex.FromExport(asset.Exports.IndexOf(Find(after))).Index);
        if (after is not null && at < 0)
        {
            throw new KeyNotFoundException($"{after} in {panel}");
        }
        list.Insert(at < 0 ? list.Count : at + 1, new ObjectPropertyData(FName.DefineDummy(asset, "0")) { Value = slotRef });
        toSlots.Value = Renumber(model, list);
    }

    private static PropertyData[] Renumber(Model model, IEnumerable<ObjectPropertyData> items) =>
        [.. items.Select((x, i) => new ObjectPropertyData(FName.DefineDummy(model.Asset, i.ToString(), int.MinValue)) { Value = x.Value })];
}
