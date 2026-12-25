using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>Index-independent names for import and export references.</summary>
public static class Refs
{
    /// <summary>
    /// <c>null</c>, <c>I:&lt;outer chain&gt;</c> for an import (e.g. <c>I:/Script/UMG.Button</c>) or
    /// <c>E:&lt;outer chain&gt;</c> for an export below the package (e.g. <c>E:MechlabWidget.EventGraph.K2Node_Event_3</c>).
    /// </summary>
    public static string Path(UAsset asset, FPackageIndex? index) => index switch
    {
        null => "null",
        { Index: 0 } => "null",
        { Index: < 0 } => "I:" + Chain(asset, index),
        _ => "E:" + Chain(asset, index),
    };

    private static string Chain(UAsset asset, FPackageIndex index)
    {
        var parts = new List<string>();
        for (var i = index; i is { Index: not 0 }; i = Outer(asset, i))
        {
            parts.Add(Name(asset, i));
        }
        parts.Reverse();
        return string.Join(".", parts);
    }

    private static FPackageIndex Outer(UAsset asset, FPackageIndex i) =>
        i.IsImport() ? i.ToImport(asset).OuterIndex : i.ToExport(asset).OuterIndex;

    private static string Name(UAsset asset, FPackageIndex i) =>
        (i.IsImport() ? i.ToImport(asset).ObjectName : i.ToExport(asset).ObjectName).ToString();
}
