using ModPort.EdGraph;
using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace ModPort;

/// <summary>Self-checks against real assets: UAssetAPI binary round trip and the pin codec round trip.</summary>
public static class Verify
{
    public sealed record Result(string Path, int Nodes, IReadOnlyList<string> Failures);

    public static Result Asset(string path)
    {
        var asset = new UAsset(path, EngineVersion.VER_UE4_26);
        var nodes = Nodes.All(asset).Where(n => n.Extras is { Length: > 0 }).ToList();
        var failures = nodes
            .Select(n =>
            {
                try
                {
                    return PinCodec.Write(PinCodec.Read(n.Extras, asset), asset).AsSpan().SequenceEqual(n.Extras)
                        ? null
                        : $"{n.ObjectName}: re-encoded pin bytes differ";
                }
                catch (Exception ex) when (ex is FormatException or EndOfStreamException or InvalidOperationException)
                {
                    return $"{n.ObjectName}: {ex.Message}";
                }
            })
            .OfType<string>()
            .ToList();
        if (!asset.WriteData().ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(path)))
        {
            failures.Add("asset: UAssetAPI write differs from source");
        }
        return new Result(path, nodes.Count, failures);
    }

    /// <summary>
    /// Every name bound to <paramref name="asset"/> with a valid index, every reference in range. Run after editing an
    /// asset in memory and before writing it: a stray donor name or index serializes silently into garbage.
    /// </summary>
    /// <summary>Mirrors UAssetAPI's Import reader: editor assets since VER_UE4_NON_OUTER_PACKAGE_IMPORT store it.</summary>
    private static bool PackageNameSerialized(UAsset asset) =>
        asset.ObjectVersion >= ObjectVersion.VER_UE4_NON_OUTER_PACKAGE_IMPORT && !asset.IsFilterEditorOnly;

    private static bool Resolves(FName name)
    {
        try
        {
            _ = name.Value?.Value;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    public static List<string> Consistency(UAsset asset)
    {
        var problems = new List<string>();
        var names = asset.GetNameMapIndexList().Count;
        if (asset.ImportBits is { } bits && bits.Length != asset.Imports.Count)
        {
            problems.Add($"asset registry: {bits.Length} import bits for {asset.Imports.Count} imports");
        }
        for (var i = 0; i < asset.Imports.Count; i++)
        {
            var im = asset.Imports[i];
            var bad = new[] { im.ClassPackage, im.ClassName, im.ObjectName, im.PackageName }
                .Where(n => n is not null && (n.Asset != asset || !Resolves(n)))
                .Concat(PackageNameSerialized(asset) && im.PackageName is null ? [null] : Array.Empty<FName?>());
            if (bad.Any())
            {
                problems.Add($"import [{-(i + 1)}] {im.ObjectName}: name not bound to the asset, or PackageName missing");
            }
        }
        foreach (var g in asset.Exports.GroupBy(e => (e.OuterIndex.Index, Name: e.ObjectName.ToString().ToUpperInvariant())).Where(g => g.Count() > 1))
        {
            problems.Add($"{g.Count()} exports named {g.First().ObjectName} in outer {g.Key.Index}");
        }
        for (var i = 0; i < asset.Exports.Count; i++)
        {
            var e = asset.Exports[i];
            var where = $"[{i + 1}] {e.ObjectName}";
            new Walker(
                x =>
                {
                    if (x.Index > asset.Exports.Count || -x.Index > asset.Imports.Count)
                    {
                        problems.Add($"{where}: reference {x.Index} out of range");
                    }
                },
                n =>
                {
                    if (!n.IsDummy && !ReferenceEquals(n.Asset, asset))
                    {
                        problems.Add($"{where}: name '{n}' bound to another asset");
                    }
                    else if (!n.IsDummy)
                    {
                        try
                        {
                            _ = n.Value?.Value;
                        }
                        catch (ArgumentOutOfRangeException)
                        {
                            problems.Add($"{where}: name index out of range ({names} names)");
                        }
                    }
                }).Walk(e);
        }
        return problems;
    }
}
