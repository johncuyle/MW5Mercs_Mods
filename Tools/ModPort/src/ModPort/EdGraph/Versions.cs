using UAssetAPI;
using UAssetAPI.CustomVersions;
using UAssetAPI.UnrealTypes;

namespace ModPort.EdGraph;

/// <summary>
/// The custom-version gates that change the pin and text layout (EdGraphPin.cpp, EdGraphNode.cpp, Text.cpp in
/// UE 4.26). An asset keeps the versions it was last saved with, so older, never re-saved assets use older layouts.
/// </summary>
public sealed record Versions(
    bool PinsInNode,
    bool PinsStoreFName,
    bool ContainerType,
    bool AdvancedContainers,
    bool UObjectWrapper,
    bool CultureInvariantText,
    bool TextArgumentIsVariant)
{
    // FBlueprintsObjectVersion is missing from UAssetAPI's enums; values from BlueprintsObjectVersion.h.
    private const int EdGraphPinOptimized = 4;
    private const int AdvancedContainerSupport = 6;

    public static Versions Of(UAsset asset)
    {
        if (asset.ObjectVersion < ObjectVersion.VER_UE4_SERIALIZE_PINTYPE_CONST)
        {
            throw new FormatException($"object version {asset.ObjectVersion} predates the supported pin layout");
        }
        int framework = asset.GetCustomVersion("FFrameworkObjectVersion");
        int editor = asset.GetCustomVersion("FEditorObjectVersion");
        int blueprints = asset.GetCustomVersion("FBlueprintsObjectVersion");
        return new Versions(
            PinsInNode: blueprints >= EdGraphPinOptimized,
            PinsStoreFName: framework >= (int)FFrameworkObjectVersion.PinsStoreFName,
            ContainerType: framework >= (int)FFrameworkObjectVersion.EdGraphPinContainerType,
            AdvancedContainers: blueprints >= AdvancedContainerSupport,
            UObjectWrapper: asset.GetCustomVersion("FReleaseObjectVersion") >= (int)FReleaseObjectVersion.PinTypeIncludesUObjectWrapperFlag,
            CultureInvariantText: editor >= (int)FEditorObjectVersion.CultureInvariantTextSerializationKeyStability,
            TextArgumentIsVariant: editor >= (int)FEditorObjectVersion.TextFormatArgumentDataIsVariant);
    }
}

/// <summary>
/// A pin name or category. Since FFrameworkObjectVersion::PinsStoreFName these are FNames; before that they were
/// FStrings, whose empty/null distinction has to survive a round trip.
/// </summary>
public sealed record Label(FName? Name, FString? Legacy)
{
    public static Label Read(AssetBinaryReader r, Versions v) => v.PinsStoreFName ? new(r.ReadFName(), null) : new(null, r.ReadFString());

    public void Write(AssetBinaryWriter w, Versions v)
    {
        if (v.PinsStoreFName)
        {
            w.Write(Name ?? new FName(w.Asset, Legacy?.Value is { Length: > 0 } s ? s : "None"));
        }
        else
        {
            w.Write(Legacy ?? (Name is null || Name.Value?.Value == "None" ? null : Name.Value));
        }
    }

    public string Value => Name?.ToString() ?? Legacy?.Value ?? "";

    public override string ToString() => Value;

    public bool Equals(Label? other) => other is not null && Value == other.Value;

    public override int GetHashCode() => Value.GetHashCode();
}
