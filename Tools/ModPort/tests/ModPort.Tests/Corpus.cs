namespace ModPort.Tests;

/// <summary>
/// Real assets for the round-trip tests. The vanilla assets can't be redistributed, so the corpus is a local
/// directory of .uasset files named by <c>MODPORT_CORPUS</c>; the tests skip when it isn't set.
/// </summary>
public static class Corpus
{
    public static IEnumerable<string> Files() =>
        Environment.GetEnvironmentVariable("MODPORT_CORPUS") is { Length: > 0 } dir
            ? Directory.EnumerateFiles(dir, "*.uasset", SearchOption.AllDirectories).Order()
            : [];

    public static TheoryData<string> Data()
    {
        var data = new TheoryData<string>();
        foreach (var f in Files())
        {
            data.Add(f);
        }
        if (data.Count == 0)
        {
            data.Add("");
        }
        return data;
    }

    public static void SkipIfEmpty(string path) => Assert.SkipWhen(path.Length == 0, "MODPORT_CORPUS not set");
}
