using ModPort.EdGraph;
using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace ModPort.Tests;

public class PinCodecTests
{
    [Theory]
    [MemberData(nameof(Corpus.Data), MemberType = typeof(Corpus))]
    public void RoundTripsEveryGraphNode(string path)
    {
        Corpus.SkipIfEmpty(path);
        var asset = new UAsset(path, EngineVersion.VER_UE4_26);
        Assert.SkipUnless(Nodes.All(asset).Any(), "no graph nodes");
        var failures = Nodes.All(asset)
            .Where(n => n.Extras is { Length: > 0 })
            .Select(n =>
            {
                try
                {
                    return PinCodec.Write(PinCodec.Read(n.Extras, asset), asset).AsSpan().SequenceEqual(n.Extras)
                        ? null
                        : $"{n.ObjectName}: re-encoded bytes differ";
                }
                catch (Exception ex) when (ex is FormatException or EndOfStreamException or InvalidOperationException)
                {
                    return $"{n.ObjectName}: {ex.Message}";
                }
            })
            .OfType<string>()
            .ToList();
        Assert.Empty(failures);
    }
}
