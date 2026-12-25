using ModPort.EdGraph;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>
/// An asset's editable objects under stable keys. Graph nodes are keyed <c>node:&lt;NodeGuid&gt;</c>; other exports by
/// their outer path. Build outputs (generated and skeleton classes, CDOs, compiled functions and everything under
/// them) and editor bookkeeping are left out: the editor regenerates them.
/// </summary>
public sealed class Model
{
    public UAsset Asset { get; }

    public Versions Versions { get; }

    public IReadOnlyDictionary<string, NormalExport> Objects { get; }

    /// <summary>Export key by 1-based export index, for every modelled export.</summary>
    public IReadOnlyDictionary<int, string> Keys { get; }

    public Model(UAsset asset)
    {
        Asset = asset;
        Versions = Versions.Of(asset);
        var keyed = asset.Exports
            .Select((e, i) => (Export: e, Index: i + 1))
            .Where(x => x.Export is NormalExport and not FunctionExport && !IsBuildOutput(asset, x.Export))
            .Select(x => (x.Index, Key: KeyOf(asset, (NormalExport)x.Export), Export: (NormalExport)x.Export))
            .ToList();
        var duplicates = keyed.GroupBy(x => x.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicates.Count > 0)
        {
            throw new InvalidOperationException($"duplicate export keys: {string.Join(", ", duplicates.Take(5))}");
        }
        Objects = keyed.ToDictionary(x => x.Key, x => x.Export);
        Keys = keyed.ToDictionary(x => x.Index, x => x.Key);
    }

    /// <summary>A reference as an export key when it points at a modelled export, else its <see cref="Refs.Path"/>.</summary>
    public string Ref(FPackageIndex? index) =>
        index is { Index: > 0 } && Keys.TryGetValue(index.Index, out var key) ? key : Refs.Path(Asset, index);

    public static string KeyOf(UAsset asset, NormalExport e) =>
        Nodes.IsNode(e) && NodeGuid(e) is { } guid ? $"node:{guid}" : Refs.Path(asset, FPackageIndex.FromExport(asset.Exports.IndexOf(e)));

    public static Guid? NodeGuid(NormalExport e) =>
        e.Data.FirstOrDefault(p => p.Name.ToString() == "NodeGuid") switch
        {
            StructPropertyData { Value: [GuidPropertyData g, ..] } => g.Value,
            _ => null,
        };

    private static bool IsBuildOutput(UAsset asset, Export e)
    {
        for (var x = e; x is not null; x = x.OuterIndex is { Index: > 0 } o ? o.ToExport(asset) : null)
        {
            var name = x.ObjectName.ToString();
            var cls = x.GetExportClassType()?.ToString() ?? "";
            if (name.StartsWith("Default__") || name.StartsWith("SKEL_") || cls.EndsWith("GeneratedClass") || x is FunctionExport
                || cls is "MetaData" or "SceneThumbnailInfo" or "BreakpointBase" or "Breakpoint")
            {
                return true;
            }
        }
        return false;
    }
}
