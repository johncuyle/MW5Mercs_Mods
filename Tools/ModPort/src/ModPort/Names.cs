using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>FName helpers. An FName is bound to one asset's name map, so it has to be re-bound to move between assets.</summary>
public static class Names
{
    public static FName Rebind(FName name, UAsset asset) => new(asset, name.Value, name.Number);

    public static bool Same(FName? a, FName? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.Number == b.Number && a.Value?.Value == b.Value?.Value);
}
