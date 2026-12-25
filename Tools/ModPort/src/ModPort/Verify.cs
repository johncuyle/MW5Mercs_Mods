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
}
