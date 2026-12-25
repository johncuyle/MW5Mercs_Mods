using UAssetAPI;
using UAssetAPI.ExportTypes;

namespace ModPort.EdGraph;

public static class Nodes
{
    /// <summary>Graph node exports: their extras start with the pin array.</summary>
    public static bool IsNode(Export e) =>
        e is NormalExport && e.GetExportClassType()?.Value?.Value is { } c && (c.StartsWith("K2Node") || c.StartsWith("EdGraphNode"));

    public static IEnumerable<NormalExport> All(UAsset asset) => asset.Exports.Where(IsNode).Cast<NormalExport>();
}
