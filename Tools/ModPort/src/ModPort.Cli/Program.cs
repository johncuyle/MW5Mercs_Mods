using ModPort;

return args switch
{
    ["verify", .. var paths] => VerifyCommand(paths),
    ["diff", var b, var m] => DiffCommand(b, m),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: modport verify <file-or-dir>... | diff <base> <mod>");
    return 2;
}

static int VerifyCommand(string[] paths)
{
    var files = paths.SelectMany<string, string>(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.uasset", SearchOption.AllDirectories).Order() : [p]);
    int failed = 0, nodes = 0, assets = 0;
    foreach (var f in files)
    {
        Console.Error.WriteLine(f);
        Verify.Result r;
        try
        {
            r = Verify.Asset(f);
        }
        catch (Exception ex)
        {
            r = new Verify.Result(f, 0, [$"load: {ex.GetType().Name}: {ex.Message}"]);
        }
        assets++;
        nodes += r.Nodes;
        if (r.Failures.Count > 0)
        {
            failed++;
            Console.WriteLine($"FAIL {f}");
            foreach (var m in r.Failures.Take(5))
            {
                Console.WriteLine($"  {m}");
            }
        }
    }
    Console.WriteLine($"{assets} assets, {nodes} graph nodes, {failed} failed");
    return failed == 0 ? 0 : 1;
}

static int DiffCommand(string basePath, string modPath)
{
    var d = Diff.Of(Load(basePath), Load(modPath));
    Console.WriteLine($"added {d.Added.Count}, removed {d.Removed.Count}, changed {d.Changed.Count}, wires +{d.WiresAdded.Count} -{d.WiresRemoved.Count}");
    foreach (var k in d.Added)
    {
        Console.WriteLine($"+ {k}");
    }
    foreach (var k in d.Removed)
    {
        Console.WriteLine($"- {k}");
    }
    foreach (var c in d.Changed)
    {
        Console.WriteLine($"~ {c.Key} {c.Member}");
        if (Environment.GetEnvironmentVariable("MODPORT_VERBOSE") is "1")
        {
            Console.WriteLine($"    base: {c.Base}");
            Console.WriteLine($"    mod:  {c.Mod}");
        }
    }
    foreach (var w in d.WiresAdded)
    {
        Console.WriteLine($"w+ {w}");
    }
    foreach (var w in d.WiresRemoved)
    {
        Console.WriteLine($"w- {w}");
    }
    return 0;
}

static Model Load(string path) => new(new UAssetAPI.UAsset(path, UAssetAPI.UnrealTypes.EngineVersion.VER_UE4_26));
